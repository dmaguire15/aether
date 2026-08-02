using Aether.Models;
using Microsoft.EntityFrameworkCore;
using File = Aether.Models.File;

namespace Aether.Data
{
    public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
    {
        public DbSet<Folder> Folders => Set<Folder>();
        public DbSet<File> Files => Set<File>();
        public DbSet<User> Users => Set<User>();
    }
}
