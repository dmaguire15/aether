using Aether.Data;
using Aether.Models;
using Microsoft.EntityFrameworkCore;

namespace Aether.Services;

// Every method takes the id of the signed-in user and filters by it. A caller
// can only ever reach its own rows; asking for someone else's returns nothing.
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
}
