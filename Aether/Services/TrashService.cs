using Aether.Data;
using Microsoft.EntityFrameworkCore;

namespace Aether.Services;

public enum TrashKind { Folder, Note, File }

// One line in the trash. A folder stands for everything that went in with it.
//
// Folders and notes have int ids, files have GUIDs. For a folder or a note, Id
// is its id and FileId is null; for a file, FileId is its id and Id is 0.
// Key tells all items apart whatever their kind (a folder and a note can share
// an id; every file has Id 0), for use as a list's @key.
public sealed record TrashItem(TrashKind Kind, int Id, string Name, DateTime DeletedAt, Guid? FileId = null)
{
    public string Key => Kind == TrashKind.File ? $"File:{FileId}" : $"{Kind}:{Id}";
}

// Trashed rows are hidden from every normal query by the filter in AppDbContext.
// The queries here opt out of it with IgnoreQueryFilters().
//
// Nothing is ever purged yet: a trashed file keeps its bytes in storage (and
// they keep counting against the quota) until a retention policy, in a later
// phase, deletes old trash for good.
public class TrashService(IDbContextFactory<AppDbContext> factory)
{
    public async Task<List<TrashItem>> GetItemsAsync(int userId)
    {
        await using var context = await factory.CreateDbContextAsync();

        var folders = await context.Folders.IgnoreQueryFilters()
            .Where(f => f.UserId == userId && f.DeletedAt != null)
            .Select(f => new { f.Id, f.ParentId, f.Name, DeletedAt = f.DeletedAt!.Value })
            .ToListAsync();
        var notes = await context.Notes.IgnoreQueryFilters()
            .Where(n => n.UserId == userId && n.DeletedAt != null)
            .Select(n => new { n.Id, n.FolderId, n.Title, DeletedAt = n.DeletedAt!.Value })
            .ToListAsync();
        var files = await context.Files.IgnoreQueryFilters()
            .Where(f => f.UserId == userId && f.DeletedAt != null)
            .Select(f => new { f.Id, f.FolderId, f.Name, DeletedAt = f.DeletedAt!.Value })
            .ToListAsync();

        // Something trashed along with the folder it sits in isn't listed on its
        // own; its folder is. Same timestamp = went in together.
        var trashedAt = folders.ToDictionary(f => f.Id, f => f.DeletedAt);
        bool WentInWith(int? containerId, DateTime deletedAt) =>
            containerId is not null
            && trashedAt.TryGetValue(containerId.Value, out var containerDeletedAt)
            && containerDeletedAt == deletedAt;

        var items = folders
            .Where(f => !WentInWith(f.ParentId, f.DeletedAt))
            .Select(f => new TrashItem(TrashKind.Folder, f.Id, f.Name, f.DeletedAt))
            .Concat(notes
                .Where(n => !WentInWith(n.FolderId, n.DeletedAt))
                .Select(n => new TrashItem(TrashKind.Note, n.Id, n.Title, n.DeletedAt)))
            .Concat(files
                .Where(f => !WentInWith(f.FolderId, f.DeletedAt))
                .Select(f => new TrashItem(TrashKind.File, 0, f.Name, f.DeletedAt, FileId: f.Id)));

        return items.OrderByDescending(i => i.DeletedAt).ToList();
    }

    // Puts a note back where it was. If that folder is gone it goes to the top
    // level, and if its name has been taken meanwhile it comes back as "Name (restored)".
    public async Task<bool> RestoreNoteAsync(int userId, int noteId)
    {
        await using var context = await factory.CreateDbContextAsync();
        var note = await context.Notes.IgnoreQueryFilters()
            .FirstOrDefaultAsync(n => n.UserId == userId && n.Id == noteId && n.DeletedAt != null);
        if (note is null)
            return false;

        if (note.FolderId is not null
            && !await context.Folders.AnyAsync(f => f.UserId == userId && f.Id == note.FolderId))
        {
            note.FolderId = null;
        }

        var siblings = await context.Notes
            .Where(n => n.UserId == userId && n.FolderId == note.FolderId)
            .Select(n => n.Title)
            .ToListAsync();
        if (VaultName.IsTaken(note.Title, siblings))
            note.Title = VaultName.Unique($"{note.Title} (restored)", siblings);

        note.DeletedAt = null;
        note.UpdatedAt = DateTime.UtcNow;
        await context.SaveChangesAsync();
        return true;
    }

    // Puts a file back, with the same fallbacks as a note: to the top level if
    // its folder is gone, and as "name (restored).ext" if its name was taken
    // meanwhile. Its bytes never left storage, so only the row changes.
    public async Task<bool> RestoreFileAsync(int userId, Guid fileId)
    {
        await using var context = await factory.CreateDbContextAsync();
        var file = await context.Files.IgnoreQueryFilters()
            .FirstOrDefaultAsync(f => f.UserId == userId && f.Id == fileId && f.DeletedAt != null);
        if (file is null)
            return false;

        if (file.FolderId is not null
            && !await context.Folders.AnyAsync(f => f.UserId == userId && f.Id == file.FolderId))
        {
            file.FolderId = null;
        }

        var siblings = await context.Files
            .Where(f => f.UserId == userId && f.FolderId == file.FolderId)
            .Select(f => f.Name)
            .ToListAsync();
        if (VaultName.IsTaken(file.Name, siblings))
        {
            var (stem, extension) = VaultName.SplitExtension(file.Name);
            file.Name = VaultName.UniqueFileName($"{stem} (restored){extension}", siblings);
        }

        file.DeletedAt = null;
        file.UpdatedAt = DateTime.UtcNow;
        await context.SaveChangesAsync();
        return true;
    }

    // Puts a folder back, with everything that went into the trash with it.
    public async Task<bool> RestoreFolderAsync(int userId, int folderId)
    {
        await using var context = await factory.CreateDbContextAsync();
        var folder = await context.Folders.IgnoreQueryFilters()
            .FirstOrDefaultAsync(f => f.UserId == userId && f.Id == folderId && f.DeletedAt != null);
        if (folder is null)
            return false;

        var stamp = folder.DeletedAt!.Value;

        // The folders beneath it that share its timestamp.
        var sameBatch = await context.Folders.IgnoreQueryFilters()
            .Where(f => f.UserId == userId && f.DeletedAt == stamp)
            .Select(f => new { f.Id, f.ParentId })
            .ToListAsync();
        var ids = VaultDb.WithDescendants(folder.Id, sameBatch.Select(f => (f.Id, f.ParentId))).ToList();

        if (folder.ParentId is not null
            && !await context.Folders.AnyAsync(f => f.UserId == userId && f.Id == folder.ParentId))
        {
            folder.ParentId = null;
        }

        var siblings = await context.Folders
            .Where(f => f.UserId == userId && f.ParentId == folder.ParentId)
            .Select(f => f.Name)
            .ToListAsync();
        if (VaultName.IsTaken(folder.Name, siblings))
            folder.Name = VaultName.Unique($"{folder.Name} (restored)", siblings);

        var now = DateTime.UtcNow;
        await using var transaction = await context.Database.BeginTransactionAsync();

        folder.DeletedAt = null;
        folder.UpdatedAt = now;
        await context.SaveChangesAsync();

        var beneath = ids.Where(id => id != folder.Id).ToList();
        await context.Folders.IgnoreQueryFilters()
            .Where(f => f.UserId == userId && beneath.Contains(f.Id) && f.DeletedAt == stamp)
            .ExecuteUpdateAsync(s => s
                .SetProperty(f => f.DeletedAt, (DateTime?)null)
                .SetProperty(f => f.UpdatedAt, now));
        await context.Notes.IgnoreQueryFilters()
            .Where(n => n.UserId == userId && n.FolderId != null && ids.Contains(n.FolderId.Value) && n.DeletedAt == stamp)
            .ExecuteUpdateAsync(s => s
                .SetProperty(n => n.DeletedAt, (DateTime?)null)
                .SetProperty(n => n.UpdatedAt, now));
        await context.Files.IgnoreQueryFilters()
            .Where(f => f.UserId == userId && f.FolderId != null && ids.Contains(f.FolderId.Value) && f.DeletedAt == stamp)
            .ExecuteUpdateAsync(s => s
                .SetProperty(f => f.DeletedAt, (DateTime?)null)
                .SetProperty(f => f.UpdatedAt, now));

        await transaction.CommitAsync();
        return true;
    }
}
