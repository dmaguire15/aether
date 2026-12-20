using Aether.Data;
using Aether.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Aether.Services;

public enum SaveOutcome
{
    Saved,

    // The note changed in the database after the caller loaded it.
    Conflict,

    // The note is in the trash, or never existed for this user.
    Gone,
}

// Note: the note as it is in the database after the call. On a conflict that is
// the other version; on Gone it is null.
public sealed record SaveResult(SaveOutcome Outcome, Note? Note);

// Same rules as FolderService: every query filters by the signed-in user's id,
// false means "no such note for this user", VaultRuleException means a broken rule.
public class NoteService(IDbContextFactory<AppDbContext> factory)
{
    // Characters, not bytes. Far beyond any real note; it exists so one request
    // can't store something enormous.
    public const int MaxContentLength = 500_000;

    // Every live note of the user, without the text.
    public async Task<List<NoteSummary>> GetSummariesAsync(int userId)
    {
        await using var context = await factory.CreateDbContextAsync();
        return await context.Notes
            .Where(n => n.UserId == userId)
            .OrderBy(n => n.Title)
            .Select(n => new NoteSummary(n.Id, n.FolderId, n.Title))
            .ToListAsync();
    }

    // Null when the note does not exist, is in the trash, or belongs to someone else.
    public async Task<Note?> GetNoteAsync(int userId, int noteId)
    {
        await using var context = await factory.CreateDbContextAsync();
        return await context.Notes
            .FirstOrDefaultAsync(n => n.UserId == userId && n.Id == noteId);
    }

    // folderId null = at the top level. title null = pick a free "Untitled" name.
    public async Task<Note> CreateAsync(int userId, int? folderId, string? title = null)
    {
        await using var context = await factory.CreateDbContextAsync();
        await FolderService.RequireFolderAsync(context, userId, folderId);

        var siblings = await SiblingTitlesAsync(context, userId, folderId);
        var finalTitle = title is null
            ? VaultName.Unique("Untitled", siblings)
            : VaultName.Clean(title, "note");
        if (VaultName.IsTaken(finalTitle, siblings))
            throw new VaultRuleException(TakenMessage(finalTitle));

        var now = DateTime.UtcNow;
        var note = new Note
        {
            UserId = userId,
            FolderId = folderId,
            Title = finalTitle,
            CreatedAt = now,
            UpdatedAt = now,
        };
        context.Notes.Add(note);
        await VaultDb.SaveAsync(context, TakenMessage(finalTitle));
        return note;
    }

    // A new note holding the given text, titled baseTitle, or "baseTitle 2", "baseTitle 3"...
    // if that name is taken. Used to keep a version of a note that would otherwise be lost.
    public async Task<Note> CreateWithContentAsync(int userId, int? folderId, string baseTitle, string content)
    {
        if (content.Length > MaxContentLength)
            throw new VaultRuleException("This note is too long to save.");

        await using var context = await factory.CreateDbContextAsync();
        await FolderService.RequireFolderAsync(context, userId, folderId);

        var siblings = await SiblingTitlesAsync(context, userId, folderId);
        // Leave room for a " 99" on the end so a long title can't push the name past the limit.
        var cleanBase = VaultName.Clean(
            baseTitle.Length > VaultName.MaxLength - 4 ? baseTitle[..(VaultName.MaxLength - 4)] : baseTitle,
            "note");
        var finalTitle = VaultName.Unique(cleanBase, siblings);

        var now = DateTime.UtcNow;
        var note = new Note
        {
            UserId = userId,
            FolderId = folderId,
            Title = finalTitle,
            Content = content,
            CreatedAt = now,
            UpdatedAt = now,
        };
        context.Notes.Add(note);
        await NoteIndex.StageAsync(context, note, content);
        await VaultDb.SaveAsync(context, TakenMessage(finalTitle));
        return note;
    }

    public async Task<bool> RenameAsync(int userId, int noteId, string title)
    {
        await using var context = await factory.CreateDbContextAsync();
        var note = await context.Notes.FirstOrDefaultAsync(n => n.UserId == userId && n.Id == noteId);
        if (note is null)
            return false;

        var finalTitle = VaultName.Clean(title, "note");
        if (finalTitle == note.Title)
            return true;

        var siblings = await SiblingTitlesAsync(context, userId, note.FolderId, exceptId: note.Id);
        if (VaultName.IsTaken(finalTitle, siblings))
            throw new VaultRuleException(TakenMessage(finalTitle));

        note.Title = finalTitle;
        note.UpdatedAt = DateTime.UtcNow;
        await VaultDb.SaveAsync(context, TakenMessage(finalTitle));
        return true;
    }

    // newFolderId null = move to the top level.
    public async Task<bool> MoveAsync(int userId, int noteId, int? newFolderId)
    {
        await using var context = await factory.CreateDbContextAsync();
        var note = await context.Notes.FirstOrDefaultAsync(n => n.UserId == userId && n.Id == noteId);
        if (note is null)
            return false;
        if (note.FolderId == newFolderId)
            return true;

        await FolderService.RequireFolderAsync(context, userId, newFolderId);

        var siblings = await SiblingTitlesAsync(context, userId, newFolderId);
        if (VaultName.IsTaken(note.Title, siblings))
            throw new VaultRuleException(TakenMessage(note.Title));

        note.FolderId = newFolderId;
        note.UpdatedAt = DateTime.UtcNow;
        await VaultDb.SaveAsync(context, TakenMessage(note.Title));
        return true;
    }

    // Saves the text, but only if the note is still at the version the caller
    // loaded. rowVersion is the value that came with the note when it was read.
    public async Task<SaveResult> SaveContentAsync(int userId, int noteId, string content, byte[] rowVersion)
    {
        if (content.Length > MaxContentLength)
            throw new VaultRuleException("This note is too long to save.");

        await using var context = await factory.CreateDbContextAsync();
        var note = await context.Notes.FirstOrDefaultAsync(n => n.UserId == userId && n.Id == noteId);
        if (note is null)
            return new SaveResult(SaveOutcome.Gone, null);

        // Tell EF Core which version we believe is in the database. It adds
        // "AND row_version = <that>" to the UPDATE; if no row matches, the note
        // has changed since, and SaveChanges throws.
        context.Entry(note).Property(n => n.RowVersion).OriginalValue = rowVersion;
        note.Content = content;
        note.UpdatedAt = DateTime.UtcNow;

        // The note's tags and links go in the same SaveChanges as the text, which
        // runs as one transaction: if the version check fails, none of it is kept.
        await NoteIndex.StageAsync(context, note, content);

        try
        {
            await context.SaveChangesAsync();
            return new SaveResult(SaveOutcome.Saved, note);
        }
        // Two saves of the same note at the same moment can also trip over each
        // other's tag and link rows (a duplicate key) before the version check is
        // reached. It is the same conflict, seen from another side.
        catch (DbUpdateException ex) when (
            ex is DbUpdateConcurrencyException || ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            var current = await GetNoteAsync(userId, noteId);
            return current is null
                ? new SaveResult(SaveOutcome.Gone, null)
                : new SaveResult(SaveOutcome.Conflict, current);
        }
    }

    public async Task<bool> TrashAsync(int userId, int noteId)
    {
        await using var context = await factory.CreateDbContextAsync();
        var now = DateTime.UtcNow;
        var changed = await context.Notes
            .Where(n => n.UserId == userId && n.Id == noteId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(n => n.DeletedAt, now)
                .SetProperty(n => n.UpdatedAt, now));
        return changed > 0;
    }

    private static string TakenMessage(string title) =>
        $"There is already a note named “{title}” here.";

    private static async Task<List<string>> SiblingTitlesAsync(
        AppDbContext context, int userId, int? folderId, int? exceptId = null)
    {
        return await context.Notes
            .Where(n => n.UserId == userId && n.FolderId == folderId && n.Id != exceptId)
            .Select(n => n.Title)
            .ToListAsync();
    }
}
