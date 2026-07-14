using Microsoft.EntityFrameworkCore;

namespace Aether.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<TaskItem> Tasks => Set<TaskItem>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Tasks are always queried per user.
        modelBuilder.Entity<TaskItem>()
            .HasIndex(t => t.UserId);
    }
}
