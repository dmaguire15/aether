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
    public async Task<List<TagCount>> GetTagsAsync(int userId)
    {
        await using var context = await factory.CreateDbContextAsync();
        return await context.NoteTags
            .Where(t => t.Note.UserId == userId)
            .GroupBy(t => t.Tag)
            .OrderBy(g => g.Key)
            .Select(g => new TagCount(g.Key, g.Count()))
            .ToListAsync();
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
