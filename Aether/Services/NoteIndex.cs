using Aether.Data;
using Aether.Models;
using Microsoft.EntityFrameworkCore;

namespace Aether.Services;

// Keeps the note_tags and note_links tables in step with the notes' text.
// The text is the truth; these rows are an index of it, so that tag lists,
// backlinks and the graph don't have to re-read every note.
public static class NoteIndex
{
    // Makes the note's tracked tag and link rows match `content`: removes the
    // rows that are no longer in the text and adds the new ones. It does not
    // save. The caller saves in the same SaveChangesAsync as the text, so the
    // text and its index change together or not at all.
    internal static async Task StageAsync(AppDbContext context, Note note, string content)
    {
        var found = MarkdownScanner.Scan(content);

        // A note that isn't in the database yet has no rows to compare with.
        // IgnoreQueryFilters: these are the note's rows whatever state the note
        // is in, so the comparison is right even if it was trashed a moment ago.
        var isNew = context.Entry(note).State == EntityState.Added;
        var oldTags = isNew ? [] : await context.NoteTags.IgnoreQueryFilters()
            .Where(t => t.NoteId == note.Id)
            .ToListAsync();
        var oldLinks = isNew ? [] : await context.NoteLinks.IgnoreQueryFilters()
            .Where(l => l.SourceNoteId == note.Id)
            .ToListAsync();

        // Compared exactly, as the database's key does: a link whose casing was
        // changed from [[note]] to [[Note]] is one row out and one row in.
        foreach (var row in oldTags.Where(row => !found.Tags.Contains(row.Tag)))
            context.NoteTags.Remove(row);
        foreach (var tag in found.Tags.Where(tag => oldTags.All(row => row.Tag != tag)))
            context.NoteTags.Add(new NoteTag { Note = note, Tag = tag });

        foreach (var row in oldLinks.Where(row => !found.LinkTargets.Contains(row.TargetTitle)))
            context.NoteLinks.Remove(row);
        foreach (var target in found.LinkTargets.Where(target => oldLinks.All(row => row.TargetTitle != target)))
            context.NoteLinks.Add(new NoteLink { SourceNote = note, TargetTitle = target });
    }

    // A one-time catch-up, run when the app starts. Notes written before tags
    // and links were indexed have no rows in these tables; this fills them in.
    //
    // It only does anything when some note has text and both tables are
    // completely empty: on the first start after this feature arrived. After
    // that every save keeps the index up to date. (A vault with no tags or links
    // anywhere passes the check again at every start; the notes are re-read,
    // nothing is found, and nothing is written.)
    //
    // Trashed notes are indexed too, so they are right if they are restored.
    // It must never stop the app from starting, so any error is logged and
    // swallowed: for example when the database hasn't been migrated yet.
    public static async Task BackfillAsync(IDbContextFactory<AppDbContext> factory, ILogger logger)
    {
        try
        {
            await using var context = await factory.CreateDbContextAsync();

            var needed = await context.Notes.IgnoreQueryFilters().AnyAsync(n => n.Content != "")
                && !await context.NoteTags.IgnoreQueryFilters().AnyAsync()
                && !await context.NoteLinks.IgnoreQueryFilters().AnyAsync();
            if (!needed)
                return;

            // All or nothing: if it fails halfway, the tables are left empty and
            // the next start tries again.
            await using var transaction = await context.Database.BeginTransactionAsync();

            var count = 0;
            var lastId = 0;
            while (true)
            {
                // A batch at a time, so a large database isn't read into memory at once.
                var batch = await context.Notes.IgnoreQueryFilters()
                    .Where(n => n.Id > lastId && n.Content != "")
                    .OrderBy(n => n.Id)
                    .Take(200)
                    .Select(n => new { n.Id, n.Content })
                    .ToListAsync();
                if (batch.Count == 0)
                    break;

                foreach (var note in batch)
                {
                    var found = MarkdownScanner.Scan(note.Content);
                    context.NoteTags.AddRange(found.Tags.Select(tag => new NoteTag { NoteId = note.Id, Tag = tag }));
                    context.NoteLinks.AddRange(found.LinkTargets.Select(target => new NoteLink { SourceNoteId = note.Id, TargetTitle = target }));
                }
                await context.SaveChangesAsync();
                context.ChangeTracker.Clear();

                count += batch.Count;
                lastId = batch[^1].Id;
            }

            await transaction.CommitAsync();
            logger.LogInformation("Indexed the tags and links of {Count} existing notes.", count);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Could not index the tags and links of existing notes. Tags, backlinks and the graph "
                + "will miss them until each note is saved again; the next start will try again.");
        }
    }
}
