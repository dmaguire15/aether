using Aether.Data;
using Aether.Models;
using Microsoft.EntityFrameworkCore;

namespace Aether.Services;

// Same rule as FolderService: every query filters by the signed-in user's id.
public class NoteService(IDbContextFactory<AppDbContext> factory)
{
    // folderId null = notes at the top level of the vault.
    public async Task<List<Note>> GetNotesInFolderAsync(int userId, int? folderId)
    {
        await using var context = await factory.CreateDbContextAsync();
        return await context.Notes
            .Where(n => n.UserId == userId && n.FolderId == folderId)
            .OrderBy(n => n.Title)
            .ToListAsync();
    }

    // Null when the note does not exist, is in the trash, or belongs to someone else.
    public async Task<Note?> GetNoteAsync(int userId, int noteId)
    {
        await using var context = await factory.CreateDbContextAsync();
        return await context.Notes
            .FirstOrDefaultAsync(n => n.UserId == userId && n.Id == noteId);
    }
}
