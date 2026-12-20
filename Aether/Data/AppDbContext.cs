using Aether.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Aether.Data;

// IdentityDbContext adds the account tables (AspNetUsers and friends) to the
// model. The three type arguments are: the user class, the role class, and the
// type of their primary keys.
public class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<AppUser, IdentityRole<int>, int>(options)
{
    public DbSet<Folder> Folders => Set<Folder>();
    public DbSet<Note> Notes => Set<Note>();
    public DbSet<NoteTag> NoteTags => Set<NoteTag>();
    public DbSet<NoteLink> NoteLinks => Set<NoteLink>();
    public DbSet<StoredFile> Files => Set<StoredFile>();

    // A collation that compares strings by their exact characters. Used for the
    // tag and link columns, whose values C# has already tidied (lower case,
    // trimmed). The database default treats many different strings as equal:
    // "abc" and full-width "ａｂｃ", and most emoji with one another. Under it two
    // tags or links that C# keeps apart would collide in the primary key, and
    // the note's text would fail to save along with them.
    private const string ExactCollation = "Latin1_General_100_BIN2";

    // The same exact comparison on the C# side. EF Core's SQL Server provider
    // compares string keys ignoring case unless told otherwise, so a link changed
    // from [[note]] to [[Note]] would look like no change and never be saved.
    private static readonly ValueComparer<string> ExactComparer = new(favorStructuralComparisons: false);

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

        // Same shape as notes: owned by a user, optionally in a folder, hidden
        // from normal queries while in the trash.
        builder.Entity<StoredFile>(file =>
        {
            file.HasQueryFilter(f => f.DeletedAt == null);

            file.HasOne<AppUser>().WithMany()
                .HasForeignKey(f => f.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            file.HasOne<Folder>().WithMany()
                .HasForeignKey(f => f.FolderId)
                .OnDelete(DeleteBehavior.Restrict);

            // No two live files with the same name in the same folder. Files and
            // notes are checked separately, so a note "Plan" and a file "Plan.pdf"
            // can sit side by side (see FileService for the one case that will
            // matter later).
            file.HasIndex(f => new { f.UserId, f.FolderId, f.Name })
                .IsUnique()
                .HasFilter("[deleted_at] IS NULL");

            // For adding up a user's storage. That sum counts trashed files too,
            // which the filtered index above leaves out, so it can't serve it.
            file.HasIndex(f => f.UserId)
                .IncludeProperties(f => f.SizeBytes);
        });

        // The tag and link rows belong to a note, and go when the note is
        // deleted for good. The filters hide the rows of trashed notes, the same
        // way the filter on Note hides the notes: without them a query on these
        // tables would happily return rows of notes in the trash. (EF Core also
        // warns at start-up when a filtered entity like Note is the required
        // end of a relationship whose other end has no filter.)
        builder.Entity<NoteTag>(tag =>
        {
            tag.HasKey(t => new { t.NoteId, t.Tag });
            tag.Property(t => t.Tag)
                .UseCollation(ExactCollation)
                .Metadata.SetValueComparer(ExactComparer);

            tag.HasOne(t => t.Note).WithMany()
                .HasForeignKey(t => t.NoteId)
                .OnDelete(DeleteBehavior.Cascade);

            tag.HasQueryFilter(t => t.Note.DeletedAt == null);

            // For "which notes carry this tag".
            tag.HasIndex(t => t.Tag);
        });

        builder.Entity<NoteLink>(link =>
        {
            link.HasKey(l => new { l.SourceNoteId, l.TargetTitle });
            link.Property(l => l.TargetTitle)
                .UseCollation(ExactCollation)
                .Metadata.SetValueComparer(ExactComparer);

            link.HasOne(l => l.SourceNote).WithMany()
                .HasForeignKey(l => l.SourceNoteId)
                .OnDelete(DeleteBehavior.Cascade);

            link.HasQueryFilter(l => l.SourceNote.DeletedAt == null);
        });
    }
}
