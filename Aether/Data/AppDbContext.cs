using Aether.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Aether.Data;

// IdentityDbContext adds the account tables (AspNetUsers and friends) to the
// model. The three type arguments are: the user class, the role class, and the
// type of their primary keys.
public class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<AppUser, IdentityRole<int>, int>(options)
{
    public DbSet<Folder> Folders => Set<Folder>();
    public DbSet<Note> Notes => Set<Note>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<Folder>(folder =>
        {
            // Every query on Folders skips trashed rows unless it says IgnoreQueryFilters().
            folder.HasQueryFilter(f => f.DeletedAt == null);

            folder.HasOne<AppUser>().WithMany()
                .HasForeignKey(f => f.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            folder.HasOne<Folder>().WithMany()
                .HasForeignKey(f => f.ParentId)
                .OnDelete(DeleteBehavior.Restrict);

            // No two live folders with the same name in the same place.
            folder.HasIndex(f => new { f.UserId, f.ParentId, f.Name })
                .IsUnique()
                .HasFilter("[deleted_at] IS NULL");
        });

        builder.Entity<Note>(note =>
        {
            note.HasQueryFilter(n => n.DeletedAt == null);

            note.HasOne<AppUser>().WithMany()
                .HasForeignKey(n => n.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            note.HasOne<Folder>().WithMany()
                .HasForeignKey(n => n.FolderId)
                .OnDelete(DeleteBehavior.Restrict);

            note.HasIndex(n => new { n.UserId, n.FolderId, n.Title })
                .IsUnique()
                .HasFilter("[deleted_at] IS NULL");
        });
    }
}
