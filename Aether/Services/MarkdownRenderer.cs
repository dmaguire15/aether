using Aether.Models;
using Markdig;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Aether.Services;

/// <summary>
/// Turns a note's markdown into HTML that is safe to put on a page as raw markup.
/// Notes will be shareable later, so we assume the markdown may be hostile.
/// </summary>
public static class MarkdownRenderer
{
    // Built once: building a pipeline is not free, and it is safe to share between calls.
    //
    // We list the extensions one by one instead of calling UseAdvancedExtensions().
    // The advanced set includes "generic attributes", which lets markdown write
    // {onclick=...} and have it come out as a real HTML attribute.
    //
    // DisableHtml() turns raw HTML in the markdown (<script>, <img onerror=...>) into
    // plain text, so it is shown to the reader instead of being run by the browser.
    //
    // MarkdownScanner parses with this same pipeline, so what the preview shows
    // as a tag or a link is exactly what gets indexed.
    internal static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .DisableHtml()
        .UsePipeTables()
        .UseTaskLists()
        .UseAutoLinks()
        .UseEmphasisExtras()      // ~~strikethrough~~
        .UseAutoIdentifiers()     // ids on headings, so "#section" links work
        .Use<WikiLinksAndTagsExtension>()   // [[wiki links]], #tags and ![[embeds]]
        .Build();

    // Every [[wiki link]] comes out as "missing", since there are no titles to
    // look it up in. Use the overload below to turn them into real links.
    public static string ToHtml(string? markdown) => ToHtml(markdown, null);

    // resolveNote turns a link's target title into the id of the note it means,
    // or null when there is none. Build it with NoteLinkResolver.Create, so the
    // preview follows the same rule as backlinks and the graph.
    // Every ![[embedded file]] comes out as "missing"; use the overload below.
    public static string ToHtml(string? markdown, Func<string, int?>? resolveNote) =>
        ToHtml(markdown, resolveNote, null);

    // resolveFile turns the name in an ![[embed]] into the file it means, or
    // null when there is none. Build it with FileLinkResolver.Create.
    public static string ToHtml(
        string? markdown, Func<string, int?>? resolveNote, Func<string, FileSummary?>? resolveFile)
    {
        if (string.IsNullOrEmpty(markdown))
            return "";

        var document = Markdown.Parse(markdown, Pipeline);
        MakeLinksSafe(document);
        foreach (var link in document.Descendants<WikiLinkInline>())
            link.NoteId = resolveNote?.Invoke(link.Target);
        foreach (var embed in document.Descendants<FileEmbedInline>())
            embed.File = resolveFile?.Invoke(embed.Target);
        return document.ToHtml(Pipeline);
    }

    // Where a [[wiki link]] to a note goes.
    public static string NoteUrl(int noteId) => $"/note/{noteId}";

    // Where a file's bytes are: the download endpoint (Api/FileEndpoints.cs),
    // which checks the file belongs to whoever is asking.
    public static string FileUrl(Guid fileId) => $"/api/v1/files/{fileId:D}";

    // Where a #tag goes: "/tag/project/alpha". Each part between the slashes is
    // percent-encoded on its own, so the slashes stay slashes.
    public static string TagUrl(string tag) =>
        "/tag/" + string.Join('/', tag.Split('/').Select(Uri.EscapeDataString));

    // DisableHtml() stops raw tags, but a markdown link like [x](javascript:alert(1))
    // is still valid markdown and would become a clickable script link. So after parsing,
    // we check every link and image address and swap bad ones for "#".
    private static void MakeLinksSafe(MarkdownDocument document)
    {
        foreach (var link in document.Descendants<LinkInline>())
        {
            if (!IsSafeUrl(link.Url, allowMailto: !link.IsImage))
                link.Url = "#";
            else if (!link.IsImage)
                OpenInNewTabIfExternal(link, link.Url);
        }

        // <https://...> style links are a different node type from [text](url).
        foreach (var autolink in document.Descendants<AutolinkInline>())
        {
            // Email autolinks hold just the address; Markdig adds "mailto:" itself.
            if (autolink.IsEmail)
                continue;

            if (!IsSafeUrl(autolink.Url, allowMailto: true))
                autolink.Url = "#";
            else
                OpenInNewTabIfExternal(autolink, autolink.Url);
        }
    }

    // A link to another website would otherwise replace the whole app in this tab.
    // Only http(s) addresses count: relative links, "#section" and mailto: stay as they
    // are. "noopener noreferrer" stops the other site from reaching back to our page.
    private static void OpenInNewTabIfExternal(Inline link, string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return;

        var attributes = link.GetAttributes();
        attributes.AddPropertyIfNotExist("target", "_blank");
        attributes.AddPropertyIfNotExist("rel", "noopener noreferrer");
    }

    private static bool IsSafeUrl(string? url, bool allowMailto)
    {
        if (string.IsNullOrEmpty(url))
            return true;

        // Browsers ignore tabs, newlines and other control characters (and leading
        // spaces) when reading a URL, so "java\tscript:" still means "javascript:".
        // Strip them the same way before we look at the scheme.
        var cleaned = new string(url.Where(c => c > ' ' && c != '\u007f').ToArray());

        // A scheme is the text before the first ':' - but only if no '/', '?' or '#'
        // comes first. Otherwise the colon is just part of a path or query.
        var colon = cleaned.IndexOf(':');
        var firstPathChar = cleaned.IndexOfAny(['/', '?', '#']);
        var hasScheme = colon > 0 && (firstPathChar == -1 || colon < firstPathChar);

        if (!hasScheme)
            return true; // relative address: "page", "/page", "#top", "?q=1", "./x"

        var scheme = cleaned[..colon];
        return scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
            || scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
            || (allowMailto && scheme.Equals("mailto", StringComparison.OrdinalIgnoreCase));
    }
}
