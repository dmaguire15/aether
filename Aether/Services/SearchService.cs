using System.Globalization;
using Aether.Data;
using Microsoft.EntityFrameworkCore;

namespace Aether.Services;

// One search hit. Snippet: about 160 characters of the note's text around the
// first place a search word appears, on one line, with "…" where it was cut.
// Empty when the words were found only in the title.
public sealed record SearchResult(int NoteId, int? FolderId, string Title, string Snippet);

// Finds the user's live notes containing every word of a query, in the title or
// the text. Plain LIKE matching rather than SQL Server full-text search: no
// extra setup, and fast enough for a personal vault.
public class SearchService(IDbContextFactory<AppDbContext> factory)
{
    // Each word adds two LIKE tests to the SQL. The limits keep a silly query
    // (a pasted page, say) from building an enormous statement.
    public const int MaxWords = 8;
    public const int MaxQueryLength = 200;
    public const int MaxResults = 200;

    private const int SnippetLength = 160;

    // The character that makes LIKE read the next character literally.
    private const string LikeEscape = "\\";

    // Notes whose title holds every word come first, then the rest; each group
    // in title order. An empty query finds nothing.
    public async Task<List<SearchResult>> SearchAsync(int userId, string? query, int max = 50)
    {
        var words = Words(query);
        if (words.Count == 0 || max <= 0)
            return [];
        max = Math.Min(max, MaxResults);

        await using var context = await factory.CreateDbContextAsync();

        // Each Where adds "AND (...)" to the SQL, one per word. The database's
        // collation makes LIKE ignore case.
        var inTitle = context.Notes.Where(n => n.UserId == userId);
        var anywhere = context.Notes.Where(n => n.UserId == userId);
        foreach (var word in words)
        {
            var pattern = "%" + EscapeLike(word) + "%";
            inTitle = inTitle.Where(n => EF.Functions.Like(n.Title, pattern, LikeEscape));
            anywhere = anywhere.Where(n =>
                EF.Functions.Like(n.Title, pattern, LikeEscape) || EF.Functions.Like(n.Content, pattern, LikeEscape));
        }

        // The text comes along to cut the snippet from. That is at most `max`
        // notes, and a note can't be longer than NoteService.MaxContentLength.
        var hits = await inTitle
            .OrderBy(n => n.Title).ThenBy(n => n.Id)
            .Take(max)
            .Select(n => new Hit(n.Id, n.FolderId, n.Title, n.Content))
            .ToListAsync();

        if (hits.Count < max)
        {
            var alreadyFound = hits.Select(h => h.Id).ToList();
            hits.AddRange(await anywhere
                .Where(n => !alreadyFound.Contains(n.Id))
                .OrderBy(n => n.Title).ThenBy(n => n.Id)
                .Take(max - hits.Count)
                .Select(n => new Hit(n.Id, n.FolderId, n.Title, n.Content))
                .ToListAsync());
        }

        return hits
            .Select(h => new SearchResult(h.Id, h.FolderId, h.Title, Snippet(h.Content, words)))
            .ToList();
    }

    private sealed record Hit(int Id, int? FolderId, string Title, string Content);

    // The query split at whitespace, each word once, at most MaxWords of them.
    private static List<string> Words(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return [];

        var text = query.Length > MaxQueryLength ? query[..MaxQueryLength] : query;
        return text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxWords)
            .ToList();
    }

    // In LIKE, '%', '_' and '[' are wildcards. Putting the escape character in
    // front of each (and of itself) makes them match only themselves, so a
    // search for "100%" finds "100%" and not "1000".
    private static string EscapeLike(string word) =>
        word.Replace(LikeEscape, LikeEscape + LikeEscape)
            .Replace("%", LikeEscape + "%")
            .Replace("_", LikeEscape + "_")
            .Replace("[", LikeEscape + "[");

    private static string Snippet(string content, List<string> words)
    {
        // Matches the way the database's LIKE does: ignoring case, full-width or
        // half-width forms and kana type, but not accents.
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth | CompareOptions.IgnoreKanaType;
        var compare = CultureInfo.InvariantCulture.CompareInfo;

        var first = -1;
        foreach (var word in words)
        {
            var at = compare.IndexOf(content, word, options);
            if (at >= 0 && (first < 0 || at < first))
                first = at;
        }
        if (first < 0)
            return "";

        // A third of the snippet before the match and the rest after it. Near
        // the end of the text, the window slides back to stay full.
        var start = Math.Max(0, first - SnippetLength / 3);
        var end = Math.Min(content.Length, start + SnippetLength);
        start = Math.Max(0, end - SnippetLength);

        // Don't cut an emoji (or any character stored as two UTF-16 units) in half.
        if (start > 0 && char.IsLowSurrogate(content[start]))
            start++;
        if (end < content.Length && char.IsLowSurrogate(content[end]))
            end--;

        // Newlines, tabs and runs of spaces become single spaces: one line.
        var piece = string.Join(' ', content[start..end].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return (start > 0 ? "…" : "") + piece + (end < content.Length ? "…" : "");
    }
}
