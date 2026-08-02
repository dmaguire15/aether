using Aether.Data;
using Aether.Models;
using Microsoft.EntityFrameworkCore;

namespace Aether.Services
{
    public class FolderService(IDbContextFactory<AppDbContext> factory)
    {
        public async Task<List<Folder>> GetFoldersByUserIdAsync(int userId)
        {
            await using var context = await factory.CreateDbContextAsync();
            return await context.Folders.Where(f => f.UserId == userId).ToListAsync();
        }
        public async Task<Folder> GetFolderById(int folderId)
        {
            await using var context = await factory.CreateDbContextAsync();
            return await context.Folders.Where(f => f.Id == folderId).FirstOrDefaultAsync() ?? new Folder() { Id = 0 };
        }
    }
}
