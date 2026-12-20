using Aether.Models;

namespace Aether.Services;

/// <summary>
/// The one rule for which file an <c>![[name]]</c> embed means. The same idea
/// as NoteLinkResolver, so embeds and links behave alike.
/// </summary>
public static class FileLinkResolver
{
    // files: the user's live files. fromFolderId: the folder of the note the
    // embed is written in (null = top level).
    //
    // The rule: names match ignoring case. Names are unique within a folder, so
    // two matches are always in different folders; the one in the same folder
    // as the note wins. Failing that, the top level, then the folder with the
    // lowest id (the oldest), so the answer never depends on the order of the
    // list. No match gives null.
    public static Func<string, FileSummary?> Create(IEnumerable<FileSummary> files, int? fromFolderId)
    {
        var byName = files.ToLookup(f => f.Name, StringComparer.OrdinalIgnoreCase);
        return name => byName[name.Trim()]
            .OrderByDescending(f => f.FolderId == fromFolderId)
            .ThenBy(f => f.FolderId)   // null (the top level) sorts first
            .ThenBy(f => f.Id)         // only for lists that break the unique-name rule
            .FirstOrDefault();
    }
}
