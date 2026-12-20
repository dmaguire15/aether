using System.Globalization;
using Markdig;
using Markdig.Helpers;
using Markdig.Parsers;
using Markdig.Parsers.Inlines;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Aether.Models;

namespace Aether.Services;

// [[Wiki links]] and #tags, taught to Markdig as two more kinds of inline element
// (like **bold** or `code`). Because they are part of the parse, Markdig itself
// keeps them out of code spans and code blocks, and the preview (MarkdownRenderer)
// and the index (MarkdownScanner) can't disagree: both read the same parse.
//
// The pieces: two inline classes (what was found), two parsers (how to find it),
// two renderers (how it becomes HTML), and the extension that plugs them into
// the pipeline.

/// <summary>
/// A wiki link: <c>[[Target]]</c>, <c>[[Target|shown text]]</c>, <c>[[Target#Heading]]</c>
/// or <c>[[Target#Heading|shown text]]</c>.
/// </summary>
public sealed class WikiLinkInline : LeafInline
{
    // The title of the note it points at: the part before any '#' or '|', trimmed.
    public required string Target { get; init; }

    // The part after '#', trimmed. Null when there is none. Kept for later; the
    // link itself goes to the note, not to the heading.
    public string? Heading { get; init; }

    // What the reader sees: the part after '|', or the target when there is none.
    public required string Label { get; init; }

    // Exactly as typed, brackets included. Used if the link has to turn back into text.
    public required string Source { get; init; }

    // Filled in by MarkdownRenderer just before rendering: the id of the note the
    // target resolves to, or null when there is no such note.
    public int? NoteId { get; set; }
}

/// <summary>A tag: <c>#project/alpha</c>.</summary>
public sealed class TagInline : LeafInline
{
    // Lower case, without the '#'. This is what is stored and compared.
    public required string Tag { get; init; }

    // As typed, without the '#'. This is what the reader sees.
    public required string Written { get; init; }
}

// Finds [[...]]. Runs before Markdig's own link parser, which also starts at '['.
internal sealed class WikiLinkParser : InlineParser
{
    public WikiLinkParser()
    {
        OpeningCharacters = ['['];
    }

    // Returning false means "not mine": Markdig then tries its other parsers on
    // the same text, so a failed [[...]] ends up as ordinary text, as typed.
    public override bool Match(InlineProcessor processor, ref StringSlice slice)
    {
        if (slice.PeekChar() != '[')
            return false;

        // Look for the closing "]]" on the same line. Any other bracket on the
        // way means it isn't a wiki link: they don't nest. (slice.End is the
        // index of the last character, not one past it.)
        var text = slice.Text;
        var contentStart = slice.Start + 2;
        var close = -1;
        for (var i = contentStart; i <= slice.End; i++)
        {
            var c = text[i];
            if (c == ']' && i < slice.End && text[i + 1] == ']')
            {
                close = i;
                break;
            }
            if (c is '[' or ']' or '\n' or '\r')
                return false;
        }
        if (close < 0)
            return false;

        var inside = text[contentStart..close];
        var pipe = inside.IndexOf('|');
        var beforePipe = pipe < 0 ? inside : inside[..pipe];
        var shown = pipe < 0 ? "" : inside[(pipe + 1)..].Trim();
        var hash = beforePipe.IndexOf('#');
        var target = (hash < 0 ? beforePipe : beforePipe[..hash]).Trim();
        var heading = hash < 0 ? "" : beforePipe[(hash + 1)..].Trim();

        // [[]], [[ ]], [[|x]], [[#x]]: nothing to point at, so not a link.
        if (target.Length == 0)
            return false;

        var lastBracket = close + 1;
        var start = processor.GetSourcePosition(slice.Start, out var line, out var column);
        processor.Inline = new WikiLinkInline
        {
            Target = target,
            Heading = heading.Length == 0 ? null : heading,
            Label = shown.Length == 0 ? target : shown,
            Source = text[slice.Start..(lastBracket + 1)],
            Span = new SourceSpan(start, processor.GetSourcePosition(lastBracket)),
            Line = line,
            Column = column,
        };
        slice.Start = lastBracket + 1;
        return true;
    }
}

// Finds #tags.
internal sealed class TagParser : InlineParser
{
    // A tag may follow these, as well as whitespace or the start of the text.
    // '*', '~' and '|' are there so a tag can sit inside **bold**, ~~strikethrough~~
    // and a table cell written without spaces.
    private const string CanFollow = "([{,;:\"'*~|";

    public TagParser()
    {
        OpeningCharacters = ['#'];
    }

    public override bool Match(InlineProcessor processor, ref StringSlice slice)
    {
        if (!AtTagStart(processor, ref slice))
            return false;

        // Take letters, digits, '_', '-' and '/' after the '#'. A '/' only
        // separates two parts: one at the start or straight after another '/'
        // ends the tag.
        var text = slice.Text;
        var first = slice.Start + 1;
        var end = first; // one past the last character of the tag
        while (end <= slice.End && IsTagCharacter(text[end]))
        {
            if (text[end] == '/' && (end == first || text[end - 1] == '/'))
                break;
            end++;
        }

        // "#todo-" and "#a/b/" are the tags "todo" and "a/b"; the rest stays text.
        while (end > first && text[end - 1] is '/' or '-')
            end--;

        var length = end - first;
        if (length == 0 || length > NoteTag.MaxLength)
            return false;

        var written = text.Substring(first, length);
        // "#123" and "#2024-01" are numbers, not tags.
        if (!written.Any(char.IsLetter))
            return false;

        var start = processor.GetSourcePosition(slice.Start, out var line, out var column);
        processor.Inline = new TagInline
        {
            Tag = written.ToLowerInvariant(),
            Written = written,
            Span = new SourceSpan(start, processor.GetSourcePosition(end - 1)),
            Line = line,
            Column = column,
        };
        slice.Start = end;
        return true;
    }

    // The '#' must start the text, or come after whitespace or one of CanFollow.
    // This is what keeps "a#b", "x.com/#top", "&#39;" and the second '#' of "##"
    // from counting. (A heading's "# " never reaches here: Markdig removes it
    // before reading the heading's text.)
    private static bool AtTagStart(InlineProcessor processor, ref StringSlice slice)
    {
        // Nothing parsed yet in this paragraph, heading or list item: the '#' is
        // the first character of its text.
        if (processor.Root is { FirstChild: null })
            return true;

        var before = slice.PeekCharExtra(-1);
        return before == '\0' || char.IsWhiteSpace(before) || CanFollow.Contains(before);
    }

    // Letters, digits, '_', '-', '/', and the accent marks some scripts write as
    // separate characters (so a Hindi or Thai tag isn't cut off mid-word).
    private static bool IsTagCharacter(char c) =>
        char.IsLetterOrDigit(c)
        || c is '_' or '-' or '/'
        || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
}

internal sealed class WikiLinkRenderer : HtmlObjectRenderer<WikiLinkInline>
{
    protected override void Write(HtmlRenderer renderer, WikiLinkInline link)
    {
        // Markdig switches HTML off while it writes plain text, such as an
        // image's alt text. Then only the words go out.
        if (!renderer.EnableHtmlForInline)
        {
            renderer.WriteEscape(link.Label);
            return;
        }

        // The label is the only thing the user typed that reaches the page, and
        // WriteEscape turns its < > & " into entities, so it can't become markup.
        if (link.NoteId is int noteId)
        {
            renderer.Write("<a class=\"wiki-link\" href=\"")
                .Write(MarkdownRenderer.NoteUrl(noteId))
                .Write("\">");
            renderer.WriteEscape(link.Label);
            renderer.Write("</a>");
        }
        else
        {
            // data-target carries the note title the link points at, so the page
            // can offer to create that note when the link is clicked. It goes
            // through WriteEscape like the label, so it cannot break out of the
            // attribute.
            renderer.Write("<span class=\"wiki-link missing\" title=\"No note with this name yet\" data-target=\"");
            renderer.WriteEscape(link.Target);
            renderer.Write("\">");
            renderer.WriteEscape(link.Label);
            renderer.Write("</span>");
        }
    }
}

internal sealed class TagRenderer : HtmlObjectRenderer<TagInline>
{
    protected override void Write(HtmlRenderer renderer, TagInline tag)
    {
        if (!renderer.EnableHtmlForInline)
        {
            renderer.Write('#');
            renderer.WriteEscape(tag.Written);
            return;
        }

        // TagUrl percent-encodes everything but letters, digits and a few safe
        // symbols, so nothing in it can end the attribute.
        renderer.Write("<a class=\"tag\" href=\"")
            .Write(MarkdownRenderer.TagUrl(tag.Tag))
            .Write("\">#");
        renderer.WriteEscape(tag.Written);
        renderer.Write("</a>");
    }
}

/// <summary>Adds [[wiki links]] and #tags to a Markdig pipeline.</summary>
public sealed class WikiLinksAndTagsExtension : IMarkdownExtension
{
    public void Setup(MarkdownPipelineBuilder pipeline)
    {
        if (!pipeline.InlineParsers.Contains<WikiLinkParser>()
            && !pipeline.InlineParsers.InsertBefore<LinkInlineParser>(new WikiLinkParser()))
        {
            pipeline.InlineParsers.Add(new WikiLinkParser());
        }
        pipeline.InlineParsers.AddIfNotAlready<TagParser>();

        pipeline.DocumentProcessed -= TurnBackIntoTextInsideLinks;
        pipeline.DocumentProcessed += TurnBackIntoTextInsideLinks;
    }

    public void Setup(MarkdownPipeline pipeline, IMarkdownRenderer renderer)
    {
        if (renderer is HtmlRenderer html)
        {
            html.ObjectRenderers.AddIfNotAlready<WikiLinkRenderer>();
            html.ObjectRenderers.AddIfNotAlready<TagRenderer>();
        }
    }

    // Markdig parses the text of a [normal link](url) before it knows it is a
    // link, so "[see #ideas](https://x.com)" would put a tag link inside the
    // link: a link in a link, which HTML doesn't allow. The same goes for an
    // image's alt text. After the parse we turn any such tag or wiki link back
    // into the text it was typed as. This runs as part of every parse, so the
    // index doesn't count those either.
    private static void TurnBackIntoTextInsideLinks(MarkdownDocument document)
    {
        var inside = document.Descendants<LeafInline>()
            .Where(inline => inline is WikiLinkInline or TagInline
                && inline.FirstParentOfType<LinkInline>() is not null)
            .ToList();

        foreach (var inline in inside)
        {
            var typed = inline is WikiLinkInline link ? link.Source : "#" + ((TagInline)inline).Written;
            inline.ReplaceBy(new LiteralInline(typed) { Span = inline.Span, Line = inline.Line, Column = inline.Column });
        }
    }
}
