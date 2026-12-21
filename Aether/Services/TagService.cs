using Aether.Data;
using Aether.Models;
using Microsoft.EntityFrameworkCore;

namespace Aether.Services;

// A tag and the number of the user's live notes carrying it.
public sealed record TagCount(string Tag, int Count);

// Reads the note_tags index. Rows reach that table only through NoteIndex,
// whenever a note's text is saved.
//
// Ownership comes through the note: a tag row has no user id of its own, so
// every query filters on t.Note.UserId. The filter in AppDbContext leaves out
// the rows of trashed notes.
public class TagService(IDbContextFactory<AppDbContext> factory)
{
    // Every tag the user uses, in code-point order. Tags are lower case, so for
    // plain letters that is alphabetical, and a tag comes straight before the
    // tags nested under it ("project", "project/alpha", "projects").
    //
    // A tag's count is the number of notes its page lists (GetNotesAsync): the
    // notes carrying the tag or any tag nested under it, each counted once. So
    // a note tagged only #project/alpha counts towards "project" too, and a
    // note tagged both #project and #project/alpha counts once.
    public async Task<List<TagCount>> GetTagsAsync(int userId)
    {
        await using var context = await factory.CreateDbContextAsync();
        var rows = await context.NoteTags
            .Where(t => t.Note.UserId == userId)
            .Select(t => new { t.NoteId, t.Tag })
            .ToListAsync();

        // The notes that count for each tag in the list, as a set so that a
        // note reached twice (through "project" and "project/alpha") counts once.
        var notesByTag = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        foreach (var row in rows)
            notesByTag.TryAdd(row.Tag, []);

        // A note tagged "a/b/c" counts for "a/b/c", and for "a/b" and "a" too
        // if those tags are in the list. Tags that nobody wrote ("a" when only
        // "a/b" is used) aren't listed, so they get nothing.
        foreach (var row in rows)
        {
            var tag = row.Tag;
            while (true)
            {
                if (notesByTag.TryGetValue(tag, out var notes))
                    notes.Add(row.NoteId);

                var slash = tag.LastIndexOf('/');
                if (slash <= 0)
                    break;
                tag = tag[..slash];
            }
        }

        // Ordinal is code-point order, the same as the column's binary collation.
        return notesByTag
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new TagCount(pair.Key, pair.Value.Count))
            .ToList();
    }

    // The user's live notes carrying the tag or a tag nested under it: "project"
    // also finds notes tagged "project/alpha". The tag can be given with or
    // without its '#', in any case.
    public async Task<List<NoteSummary>> GetNotesAsync(int userId, string tag)
    {
        var wanted = NormalizeTag(tag);
        if (wanted.Length == 0)
            return [];
        var nestedPrefix = wanted + "/";

        await using var context = await factory.CreateDbContextAsync();
        return await context.Notes
            .Where(n => n.UserId == userId
                && context.NoteTags.Any(t => t.NoteId == n.Id
                    && (t.Tag == wanted || t.Tag.StartsWith(nestedPrefix))))
            .OrderBy(n => n.Title).ThenBy(n => n.Id)
            .Select(n => new NoteSummary(n.Id, n.FolderId, n.Title))
            .ToListAsync();
    }

    // "#Project/" -> "project": the form tags are stored in.
    public static string NormalizeTag(string? tag) =>
        (tag ?? "").Trim().TrimStart('#').TrimEnd('/').ToLowerInvariant();
}
