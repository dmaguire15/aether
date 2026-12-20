using Aether.Data;
using Aether.Models;
using Microsoft.EntityFrameworkCore;

namespace Aether.Services;

// Every method takes the id of the signed-in user and filters by it. A caller
// can only ever reach its own rows; asking for someone else's finds nothing.
//
// Methods that change one folder return false when that folder doesn't exist
// for this user, and throw VaultRuleException when the change breaks a rule.
public class FolderService(IDbContextFactory<AppDbContext> factory)
{
    public async Task<List<Folder>> GetFoldersAsync(int userId)
    {
        await using var context = await factory.CreateDbContextAsync();
        return await context.Folders
            .Where(f => f.UserId == userId)
            .OrderBy(f => f.Name)
            .ToListAsync();
    }

    // Null when the folder does not exist, is in the trash, or belongs to someone else.
    public async Task<Folder?> GetFolderAsync(int userId, int folderId)
    {
        await using var context = await factory.CreateDbContextAsync();
        return await context.Folders
            .FirstOrDefaultAsync(f => f.UserId == userId && f.Id == folderId);
    }

    // parentId null = at the top level. name null = pick a free "New folder" name.
    public async Task<Folder> CreateAsync(int userId, int? parentId, string? name = null)
    {
        await using var context = await factory.CreateDbContextAsync();
        await RequireFolderAsync(context, userId, parentId);

        var siblings = await SiblingNamesAsync(context, userId, parentId);
        var finalName = name is null
            ? VaultName.Unique("New folder", siblings)
            : VaultName.Clean(name, "folder");
        if (VaultName.IsTaken(finalName, siblings))
            throw new VaultRuleException(TakenMessage(finalName));

        var now = DateTime.UtcNow;
        var folder = new Folder
        {
            UserId = userId,
            ParentId = parentId,
            Name = finalName,
            CreatedAt = now,
            UpdatedAt = now,
        };
        context.Folders.Add(folder);
        await VaultDb.SaveAsync(context, TakenMessage(finalName));
        return folder;
    }

    public async Task<bool> RenameAsync(int userId, int folderId, string name)
    {
        await using var context = await factory.CreateDbContextAsync();
        var folder = await context.Folders.FirstOrDefaultAsync(f => f.UserId == userId && f.Id == folderId);
        if (folder is null)
            return false;

        var finalName = VaultName.Clean(name, "folder");
        if (finalName == folder.Name)
            return true;

        var siblings = await SiblingNamesAsync(context, userId, folder.ParentId, exceptId: folder.Id);
        if (VaultName.IsTaken(finalName, siblings))
            throw new VaultRuleException(TakenMessage(finalName));

        folder.Name = finalName;
        folder.UpdatedAt = DateTime.UtcNow;
        await VaultDb.SaveAsync(context, TakenMessage(finalName));
        return true;
    }

    // newParentId null = move to the top level.
    public async Task<bool> MoveAsync(int userId, int folderId, int? newParentId)
    {
        await using var context = await factory.CreateDbContextAsync();
        var folder = await context.Folders.FirstOrDefaultAsync(f => f.UserId == userId && f.Id == folderId);
        if (folder is null)
            return false;
        if (folder.ParentId == newParentId)
            return true;

        await RequireFolderAsync(context, userId, newParentId);

        // A folder can't go inside itself or inside anything beneath it.
        if (newParentId is not null)
        {
            var all = await context.Folders
                .Where(f => f.UserId == userId)
                .Select(f => new { f.Id, f.ParentId })
                .ToListAsync();
            var beneath = VaultDb.WithDescendants(folder.Id, all.Select(f => (f.Id, f.ParentId)));
            if (beneath.Contains(newParentId.Value))
                throw new VaultRuleException("A folder can't be moved inside itself.");
        }

        var siblings = await SiblingNamesAsync(context, userId, newParentId);
        if (VaultName.IsTaken(folder.Name, siblings))
            throw new VaultRuleException(TakenMessage(folder.Name));

        folder.ParentId = newParentId;
        folder.UpdatedAt = DateTime.UtcNow;
        await VaultDb.SaveAsync(context, TakenMessage(folder.Name));
        return true;
    }

    // Moves the folder to the trash together with every folder, note and file
    // inside it. They all get the same timestamp, which is how a restore knows
    // what went in together.
    public async Task<bool> TrashAsync(int userId, int folderId)
    {
        await using var context = await factory.CreateDbContextAsync();
        var all = await context.Folders
            .Where(f => f.UserId == userId)
            .Select(f => new { f.Id, f.ParentId })
            .ToListAsync();
        if (all.All(f => f.Id != folderId))
            return false;

        var ids = VaultDb.WithDescendants(folderId, all.Select(f => (f.Id, f.ParentId))).ToList();
        var now = DateTime.UtcNow;

        await using var transaction = await context.Database.BeginTransactionAsync();
        await context.Notes
            .Where(n => n.UserId == userId && n.FolderId != null && ids.Contains(n.FolderId.Value))
            .ExecuteUpdateAsync(s => s
                .SetProperty(n => n.DeletedAt, now)
                .SetProperty(n => n.UpdatedAt, now));
        await context.Files
            .Where(f => f.UserId == userId && f.FolderId != null && ids.Contains(f.FolderId.Value))
            .ExecuteUpdateAsync(s => s
                .SetProperty(f => f.DeletedAt, now)
                .SetProperty(f => f.UpdatedAt, now));
        await context.Folders
            .Where(f => f.UserId == userId && ids.Contains(f.Id))
            .ExecuteUpdateAsync(s => s
                .SetProperty(f => f.DeletedAt, now)
                .SetProperty(f => f.UpdatedAt, now));
        await transaction.CommitAsync();
        return true;
    }

    private static string TakenMessage(string name) =>
        $"There is already a folder named “{name}” here.";

    private static async Task<List<string>> SiblingNamesAsync(
        AppDbContext context, int userId, int? parentId, int? exceptId = null)
    {
        return await context.Folders
            .Where(f => f.UserId == userId && f.ParentId == parentId && f.Id != exceptId)
            .Select(f => f.Name)
            .ToListAsync();
    }

    // The folder something is about to be put into must be a live folder of this user.
    internal static async Task RequireFolderAsync(AppDbContext context, int userId, int? folderId)
    {
        if (folderId is null)
            return;

        var exists = await context.Folders.AnyAsync(f => f.UserId == userId && f.Id == folderId);
        if (!exists)
            throw new VaultRuleException("That folder doesn't exist any more.");
    }
}
