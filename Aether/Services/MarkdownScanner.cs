using Aether.Models;
using Markdig;
using Markdig.Syntax;

namespace Aether.Services;

// What a note's text tags and links to.
// Tags: lower case, without the '#', each once: "project/alpha".
// LinkTargets: the titles inside [[...]], trimmed, each once (ignoring case),
// in the casing first written.
public sealed record MarkdownScanResult(IReadOnlyList<string> Tags, IReadOnlyList<string> LinkTargets);

/// <summary>
/// Finds the #tags and [[wiki links]] in a note's markdown: what goes into the
/// note_tags and note_links tables.
/// </summary>
public static class MarkdownScanner
{
    public static MarkdownScanResult Scan(string? markdown)
    {
        if (string.IsNullOrEmpty(markdown))
            return new MarkdownScanResult([], []);

        // The renderer's pipeline, so the index and the preview always agree.
        var document = Markdown.Parse(markdown, MarkdownRenderer.Pipeline);

        // Tags over the column size are never parsed as tags in the first place.
        var tags = document.Descendants<TagInline>()
            .Select(t => t.Tag)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        // A target too long for the column can't be a note title anyway (titles
        // stop at VaultName.MaxLength), so leaving it out loses nothing.
        var links = document.Descendants<WikiLinkInline>()
            .Select(l => l.Target)
            .Where(t => t.Length <= NoteLink.MaxLength)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new MarkdownScanResult(tags, links);
    }
}
