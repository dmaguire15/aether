using Aether.Models;
using Aether.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aether.Tests;

// The note_tags and note_links rows follow the note's text.
[Collection(DatabaseCollection.Name)]
public sealed class NoteIndexTests(TestDatabase db)
{
    private readonly NoteService notes = new(db);

    [Fact]
    public async Task Saving_text_indexes_its_tags_and_links()
    {
        var user = await db.AddUserAsync();
        var note = await notes.CreateAsync(user, null, "Journal");

        await notes.SaveContentAsync(user, note.Id, "#Work and #ideas, see [[Budget]] and [[Plan|the plan]]", note.RowVersion);

        Assert.Equal(["ideas", "work"], await TagsOfAsync(db, note.Id));
        Assert.Equal(["Budget", "Plan"], await LinksOfAsync(db, note.Id));
    }

    [Fact]
    public async Task Saving_again_replaces_the_rows()
    {
        var user = await db.AddUserAsync();
        var note = await notes.CreateAsync(user, null, "Journal");
        var first = await notes.SaveContentAsync(user, note.Id, "#a #b [[X]] [[Y]] [[note]]", note.RowVersion);

        var second = await notes.SaveContentAsync(user, note.Id, "#a [[Y]] [[Z]] [[Note]]", first.Note!.RowVersion);

        Assert.Equal(SaveOutcome.Saved, second.Outcome);
        Assert.Equal(["a"], await TagsOfAsync(db, note.Id));
        Assert.Equal(["Note", "Y", "Z"], await LinksOfAsync(db, note.Id));
    }

    [Fact]
    public async Task Removing_every_tag_and_link_empties_the_rows()
    {
        var user = await db.AddUserAsync();
        var note = await notes.CreateAsync(user, null, "Journal");
        var first = await notes.SaveContentAsync(user, note.Id, "#a [[X]]", note.RowVersion);

        await notes.SaveContentAsync(user, note.Id, "plain text now", first.Note!.RowVersion);

        Assert.Empty(await TagsOfAsync(db, note.Id));
        Assert.Empty(await LinksOfAsync(db, note.Id));
    }

    [Fact]
    public async Task A_conflicting_save_leaves_the_index_alone()
    {
        var user = await db.AddUserAsync();
        var note = await notes.CreateAsync(user, null, "Journal");
        await notes.SaveContentAsync(user, note.Id, "#phone [[From phone]]", note.RowVersion);

        var stale = await notes.SaveContentAsync(user, note.Id, "#pc [[From PC]]", note.RowVersion);

        Assert.Equal(SaveOutcome.Conflict, stale.Outcome);
        Assert.Equal(["phone"], await TagsOfAsync(db, note.Id));
        Assert.Equal(["From phone"], await LinksOfAsync(db, note.Id));
    }

    [Fact]
    public async Task A_save_to_a_trashed_note_leaves_the_index_alone()
    {
        var user = await db.AddUserAsync();
        var note = await notes.CreateAsync(user, null, "Journal");
        var saved = await notes.SaveContentAsync(user, note.Id, "#kept", note.RowVersion);
        await notes.TrashAsync(user, note.Id);

        var late = await notes.SaveContentAsync(user, note.Id, "#lost", saved.Note!.RowVersion);

        Assert.Equal(SaveOutcome.Gone, late.Outcome);
        Assert.Equal(["kept"], await TagsOfAsync(db, note.Id));
    }

    [Fact]
    public async Task Create_with_content_indexes_the_text()
    {
        var user = await db.AddUserAsync();

        var note = await notes.CreateWithContentAsync(user, null, "Plan (my version)", "#draft see [[Plan]]");

        Assert.Equal(["draft"], await TagsOfAsync(db, note.Id));
        Assert.Equal(["Plan"], await LinksOfAsync(db, note.Id));
    }

    // The database's default collation would call these pairs equal and refuse
    // the second row of each; the exact collation on these columns keeps them apart.
    [Fact]
    public async Task Tags_and_links_the_default_collation_would_confuse_still_save()
    {
        var user = await db.AddUserAsync();
        var note = await notes.CreateAsync(user, null, "Journal");

        var result = await notes.SaveContentAsync(user, note.Id, "#abc #ａｂｃ [[😀]] [[😃]]", note.RowVersion);

        Assert.Equal(SaveOutcome.Saved, result.Outcome);
        Assert.Equal(2, (await TagsOfAsync(db, note.Id)).Count);
        Assert.Equal(2, (await LinksOfAsync(db, note.Id)).Count);
    }

    // ----- The one-time catch-up for notes written before the index existed -----

    [Fact]
    public async Task The_backfill_indexes_existing_notes_including_trashed_ones()
    {
        await WithFreshDatabaseAsync(async fresh =>
        {
            var user = await fresh.AddUserAsync();
            var live = await AddNoteDirectlyAsync(fresh, user, "Live", "#alpha see [[Beta]]");
            var trashed = await AddNoteDirectlyAsync(fresh, user, "Old", "#gamma", trashed: true);
            var empty = await AddNoteDirectlyAsync(fresh, user, "Empty", "");

            await NoteIndex.BackfillAsync(fresh, NullLogger.Instance);

            Assert.Equal(["alpha"], await TagsOfAsync(fresh, live));
            Assert.Equal(["Beta"], await LinksOfAsync(fresh, live));
            Assert.Equal(["gamma"], await TagsOfAsync(fresh, trashed));
            Assert.Empty(await TagsOfAsync(fresh, empty));

            // The trashed note's tag is stored but not shown.
            var tags = await new TagService(fresh).GetTagsAsync(user);
            Assert.Equal(["alpha"], tags.Select(t => t.Tag));
        });
    }

    [Fact]
    public async Task The_backfill_does_nothing_once_the_index_has_rows()
    {
        await WithFreshDatabaseAsync(async fresh =>
        {
            var user = await fresh.AddUserAsync();
            await new NoteService(fresh).CreateWithContentAsync(user, null, "Indexed", "#existing");
            var missed = await AddNoteDirectlyAsync(fresh, user, "Missed", "#missed");

            await NoteIndex.BackfillAsync(fresh, NullLogger.Instance);

            Assert.Empty(await TagsOfAsync(fresh, missed));
        });
    }

    [Fact]
    public async Task The_backfill_never_throws()
    {
        // A database that was never created: every query fails.
        var missing = new TestDatabase();

        await NoteIndex.BackfillAsync(missing, NullLogger.Instance);
    }

    // ----- Helpers -----

    // Every row, including those of trashed notes, straight from the tables.
    private static async Task<List<string>> TagsOfAsync(TestDatabase database, int noteId)
    {
        await using var context = database.CreateDbContext();
        var tags = await context.NoteTags.IgnoreQueryFilters()
            .Where(t => t.NoteId == noteId)
            .Select(t => t.Tag)
            .ToListAsync();
        return tags.Order(StringComparer.Ordinal).ToList();
    }

    private static async Task<List<string>> LinksOfAsync(TestDatabase database, int noteId)
    {
        await using var context = database.CreateDbContext();
        var links = await context.NoteLinks.IgnoreQueryFilters()
            .Where(l => l.SourceNoteId == noteId)
            .Select(l => l.TargetTitle)
            .ToListAsync();
        return links.Order(StringComparer.Ordinal).ToList();
    }

    // A note as it would have been written before the index existed: straight
    // into the table, without going through NoteService.
    private static async Task<int> AddNoteDirectlyAsync(
        TestDatabase database, int userId, string title, string content, bool trashed = false)
    {
        await using var context = database.CreateDbContext();
        var now = DateTime.UtcNow;
        var note = new Note
        {
            UserId = userId,
            Title = title,
            Content = content,
            CreatedAt = now,
            UpdatedAt = now,
            DeletedAt = trashed ? now : null,
        };
        context.Notes.Add(note);
        await context.SaveChangesAsync();
        return note.Id;
    }

    // The backfill looks at whole tables, which the shared test database fills
    // up, so these tests each get a database of their own.
    private static async Task WithFreshDatabaseAsync(Func<TestDatabase, Task> test)
    {
        var fresh = new TestDatabase();
        await fresh.InitializeAsync();
        try
        {
            await test(fresh);
        }
        finally
        {
            await fresh.DisposeAsync();
        }
    }
}
