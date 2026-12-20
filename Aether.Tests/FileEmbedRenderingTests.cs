using System.Text.RegularExpressions;
using Aether.Models;
using Aether.Services;

namespace Aether.Tests;

// How ![[embedded files]] look in the preview, and that nothing typed into
// them can turn into markup.
public class FileEmbedRenderingTests
{
    private static readonly FileSummary Photo = new(Guid.Parse("11111111-2222-3333-4444-555555555555"), null, "photo.jpg", "image/jpeg", 10);
    private static readonly FileSummary Report = new(Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"), null, "Report #3.pdf", "application/pdf", 10);
    private static readonly FileSummary Drawing = new(Guid.Parse("99999999-8888-7777-6666-555555555555"), null, "drawing.svg", "image/svg+xml", 10);

    private static readonly Func<string, FileSummary?> Resolve = FileLinkResolver.Create([Photo, Report, Drawing], null);

    private static string Render(string markdown) => MarkdownRenderer.ToHtml(markdown, null, Resolve);

    [Fact]
    public void An_image_is_shown_in_the_note()
    {
        Assert.Contains(
            "<img class=\"embed\" src=\"/api/v1/files/11111111-2222-3333-4444-555555555555\" alt=\"photo.jpg\" loading=\"lazy\">",
            Render("Look: ![[photo.jpg]]"));
    }

    [Fact]
    public void Alt_text_after_the_bar_describes_the_image()
    {
        Assert.Contains("alt=\"My cat, asleep\"", Render("![[Photo.JPG | My cat, asleep ]]"));
    }

    [Fact]
    public void Any_other_file_becomes_a_link_that_opens_in_a_new_tab()
    {
        Assert.Contains(
            "<a class=\"file-link\" href=\"/api/v1/files/aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee\" target=\"_blank\" rel=\"noopener noreferrer\">Report #3.pdf</a>",
            Render("![[Report #3.pdf]]"));
        Assert.Contains(">the report</a>", Render("![[Report #3.pdf|the report]]"));
    }

    [Fact]
    public void An_svg_is_linked_not_shown()
    {
        var html = Render("![[drawing.svg]]");

        Assert.Contains("class=\"file-link\"", html);
        Assert.DoesNotContain("<img", html);
    }

    [Fact]
    public void A_missing_file_is_marked_missing_under_its_name()
    {
        var html = Render("![[nowhere.png|a picture]]");

        Assert.Contains("<span class=\"embed missing\" title=\"No file with this name yet\">nowhere.png</span>", html);
        Assert.DoesNotContain("<img", html);
    }

    [Fact]
    public void Without_a_file_resolver_every_embed_is_missing()
    {
        Assert.Contains("embed missing", MarkdownRenderer.ToHtml("![[photo.jpg]]"));
        Assert.Contains("embed missing", MarkdownRenderer.ToHtml("![[photo.jpg]]", _ => 1));
    }

    [Fact]
    public void Embeds_and_links_live_side_by_side()
    {
        var html = MarkdownRenderer.ToHtml("[[photo.jpg]] and ![[photo.jpg]] and ![a](https://x.com/a.png)", _ => 7, Resolve);

        Assert.Contains("<a class=\"wiki-link\" href=\"/note/7\">photo.jpg</a>", html);
        Assert.Contains("<img class=\"embed\"", html);
        Assert.Contains("<img src=\"https://x.com/a.png\" alt=\"a\" />", html);
    }

    [Fact]
    public void A_hash_in_a_file_name_is_part_of_the_name_not_a_tag()
    {
        var html = Render("![[Report #3.pdf]]");

        Assert.DoesNotContain("class=\"tag\"", html);
        Assert.Empty(MarkdownScanner.Scan("![[Report #3.pdf]]").Tags);
    }

    [Fact]
    public void Empty_embeds_stay_as_typed()
    {
        var html = Render("![[]] and ![[ ]] and ![[|x]]");

        Assert.Contains("![[]] and ![[ ]] and ![[|x]]", html);
        Assert.DoesNotContain("embed", html);
    }

    [Fact]
    public void Code_is_left_alone()
    {
        var html = Render("`![[photo.jpg]]`\n\n```\n![[photo.jpg]]\n```");

        Assert.DoesNotContain("<img", html);
        Assert.DoesNotContain("embed", html);
        Assert.Contains("![[photo.jpg]]", html);
    }

    [Fact]
    public void Inside_a_normal_link_it_stays_text()
    {
        var html = Render("[see ![[photo.jpg]]](https://example.com)");

        Assert.DoesNotContain("<img", html);
        Assert.Contains(">see ![[photo.jpg]]</a>", html);
    }

    [Fact]
    public void An_embed_is_not_indexed_as_a_link_to_a_note()
    {
        var found = MarkdownScanner.Scan("![[photo.jpg]] and ![[Budget]] but also [[Plan]]");

        Assert.Equal(["Plan"], found.LinkTargets);
    }

    [Theory]
    [InlineData("![[<script>alert(1)</script>]]")]
    [InlineData("![[x\" onerror=\"alert(1)]]")]
    [InlineData("![[x' onerror='alert(1)]]")]
    [InlineData("![[photo.jpg|\" onerror=\"alert(1)]]")]
    [InlineData("![[photo.jpg|\"><script>alert(1)</script>]]")]
    [InlineData("![[photo.jpg|<img src=x onerror=alert(1)>]]")]
    [InlineData("![[x\" onmouseover=\"alert(1)|y\" onclick=\"alert(1)]]")]
    [InlineData("![[javascript:alert(1)]]")]
    [InlineData("![[photo.jpg\" src=\"https://evil.example/x.png]]")]
    public void Hostile_text_in_an_embed_stays_text(string markdown)
    {
        // Every name resolving to an image, to a PDF, and to nothing: the <img>,
        // the <a> and the <span> forms.
        var image = new FileSummary(Guid.NewGuid(), null, "x", "image/png", 1);
        var pdf = new FileSummary(Guid.NewGuid(), null, "x", "application/pdf", 1);
        foreach (var resolve in new Func<string, FileSummary?>?[] { _ => image, _ => pdf, null })
        {
            var html = MarkdownRenderer.ToHtml(markdown, null, resolve);

            // Every element a browser would see, and every attribute on it, is
            // one of ours: the user's text can't add any.
            foreach (Match element in Regex.Matches(html, "<([A-Za-z][A-Za-z0-9]*)([^>]*)>"))
            {
                Assert.Contains(element.Groups[1].Value, new[] { "p", "a", "span", "img" });
                Assert.Matches("^(\\s+[a-z-]+=\"[^\"]*\")*$", element.Groups[2].Value);
                foreach (Match attribute in Regex.Matches(element.Groups[2].Value, "([a-z-]+)=\""))
                    Assert.Contains(attribute.Groups[1].Value, new[] { "class", "href", "title", "src", "alt", "loading", "target", "rel" });
            }
            // And every address in it is a file of ours, never one the user wrote.
            foreach (Match url in Regex.Matches(html, "\\s(?:src|href)=\"([^\"]*)\""))
                Assert.StartsWith("/api/v1/files/", url.Groups[1].Value);
        }
    }

    [Fact]
    public void Hostile_text_is_shown_to_the_reader()
    {
        var html = MarkdownRenderer.ToHtml("![[<script>alert(1)</script>]]");

        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html);
    }
}
