using Aether.Models;

namespace Aether.Services;

/// <summary>
/// The one rule for which note a <c>[[Title]]</c> means. Used by the preview,
/// backlinks and the graph, so all three always agree.
/// </summary>
public static class NoteLinkResolver
{
    // notes: the user's live notes. fromFolderId: the folder of the note the
    // link is written in (null = top level).
    //
    // The rule: titles match ignoring case. Two notes can share a title if they
    // are in different folders; then the one in the same folder as the linking
    // note wins, and failing that the oldest (lowest id). No match gives null.
    public static Func<string, int?> Create(IEnumerable<NoteSummary> notes, int? fromFolderId)
    {
        var byTitle = ByTitle(notes);
        return target => Resolve(byTitle, target, fromFolderId);
    }

    // The same rule in two steps, for callers that resolve links written in many
    // different notes (LinkService): group the titles once, then resolve each
    // link from its own note's folder.
    internal static ILookup<string, NoteSummary> ByTitle(IEnumerable<NoteSummary> notes) =>
        notes.ToLookup(n => n.Title, StringComparer.OrdinalIgnoreCase);

    internal static int? Resolve(ILookup<string, NoteSummary> byTitle, string target, int? fromFolderId)
    {
        NoteSummary? best = null;
        foreach (var candidate in byTitle[target.Trim()])
        {
            if (best is null || Beats(candidate, best, fromFolderId))
                best = candidate;
        }
        return best?.Id;
    }

    private static bool Beats(NoteSummary candidate, NoteSummary best, int? fromFolderId)
    {
        var candidateIsNear = candidate.FolderId == fromFolderId;
        var bestIsNear = best.FolderId == fromFolderId;
        if (candidateIsNear != bestIsNear)
            return candidateIsNear;
        return candidate.Id < best.Id;
    }
}
