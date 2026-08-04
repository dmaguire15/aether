using Aether.Data;
using Aether.Models;
using Microsoft.EntityFrameworkCore;
using File = Aether.Models.File;

namespace Aether.Services
{
    public class FileService(IDbContextFactory<AppDbContext> factory)
    {
        public async Task<File> GetFileById(int fileId)
        {
            await using var context = await factory.CreateDbContextAsync();
            return await context.Files.Where(f => f.Id == fileId).FirstOrDefaultAsync() ?? new File() { Id = 0 };
        }
        public async Task<File> CreateFile(int folderId, string name)
        {
            
        }
    }
}
