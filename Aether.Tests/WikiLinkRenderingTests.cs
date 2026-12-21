using System.Text.RegularExpressions;
using Aether.Services;

namespace Aether.Tests;

// How [[wiki links]] and #tags look in the preview, and that nothing typed into
// them can turn into markup.
public class WikiLinkRenderingTests
{
    // Only "Budget" exists, as note 7.
    private static int? Resolve(string title) =>
        title.Equals("Budget", StringComparison.OrdinalIgnoreCase) ? 7 : null;

    [Fact]
    public void A_link_to_an_existing_note_goes_to_that_note()
    {
        var html = MarkdownRenderer.ToHtml("See [[Budget]].", Resolve);

        Assert.Contains("<a class=\"wiki-link\" href=\"/note/7\">Budget</a>", html);
    }

    [Fact]
    public void The_shown_text_replaces_the_title()
    {
        var html = MarkdownRenderer.ToHtml("[[budget#Q1|the money]]", Resolve);

        Assert.Contains("<a class=\"wiki-link\" href=\"/note/7\">the money</a>", html);
    }

    [Fact]
    public void A_heading_without_shown_text_shows_the_title()
    {
        Assert.Contains(">Budget</a>", MarkdownRenderer.ToHtml("[[Budget#Q1]]", Resolve));
    }

    [Fact]
    public void A_link_to_a_missing_note_is_marked_missing()
    {
        var html = MarkdownRenderer.ToHtml("[[Nowhere|go there]]", Resolve);

        Assert.Contains(
            "<span class=\"wiki-link missing\" role=\"button\" tabindex=\"0\" title=\"No note with this name yet. Click to create it.\" data-target=\"Nowhere\">go there</span>", html);
        Assert.DoesNotContain("<a", html);
    }

    [Fact]
    public void Without_a_resolver_every_link_is_missing()
    {
        Assert.Contains("wiki-link missing", MarkdownRenderer.ToHtml("[[Budget]]"));
    }

    [Fact]
    public void A_tag_links_to_its_tag_page()
    {
        var html = MarkdownRenderer.ToHtml("Work on #Project/Alpha today");

        Assert.Contains("<a class=\"tag\" href=\"/tag/project/alpha\">#Project/Alpha</a>", html);
    }

    [Fact]
    public void Each_part_of_a_tag_is_url_encoded()
    {
        var html = MarkdownRenderer.ToHtml("#café/über");

        Assert.Contains("href=\"/tag/caf%C3%A9/%C3%BCber\"", html);
        Assert.Contains(">#café/über</a>", html);
    }

    [Fact]
    public void Empty_links_stay_as_typed()
    {
        var html = MarkdownRenderer.ToHtml("[[]] and [[ ]] and [[|x]]", Resolve);

        Assert.Contains("[[]] and [[ ]] and [[|x]]", html);
        Assert.DoesNotContain("wiki-link", html);
    }

    [Fact]
    public void Code_is_left_alone()
    {
        var html = MarkdownRenderer.ToHtml("`[[Budget]] #tag`\n\n```\n[[Budget]] #tag\n```", Resolve);

        Assert.DoesNotContain("wiki-link", html);
        Assert.DoesNotContain("class=\"tag\"", html);
        Assert.Contains("[[Budget]] #tag", html);
    }

    [Fact]
    public void Inside_a_normal_link_they_stay_text()
    {
        var html = MarkdownRenderer.ToHtml("[see #tag and [[Budget]]](https://example.com)", Resolve);

        Assert.DoesNotContain("wiki-link", html);
        Assert.DoesNotContain("class=\"tag\"", html);
        Assert.Contains(">see #tag and [[Budget]]</a>", html);
    }

    [Fact]
    public void A_heading_with_a_tag_keeps_its_id()
    {
        var html = MarkdownRenderer.ToHtml("## Plans #work");

        Assert.Contains("<h2 id=\"plans", html);
        Assert.Contains("<a class=\"tag\" href=\"/tag/work\">#work</a></h2>", html);
    }

    [Theory]
    [InlineData("[[<script>alert(1)</script>]]")]
    [InlineData("[[a|<img src=x onerror=alert(1)>]]")]
    [InlineData("[[x\" onmouseover=\"alert(1)]]")]
    [InlineData("[[x' onmouseover='alert(1)]]")]
    [InlineData("[[x\" onmouseover=\"alert(1)|y\" onclick=\"alert(1)]]")]
    [InlineData("[[Budget#\"><script>alert(1)</script>]]")]
    [InlineData("[[Budget|\"><script>alert(1)</script>]]")]
    [InlineData("[[javascript:alert(1)]]")]
    public void Hostile_text_in_a_wiki_link_stays_text(string markdown)
    {
        // Once with every link resolving and once with none, to cover both the
        // <a> and the <span> forms.
        foreach (var resolve in new Func<string, int?>?[] { _ => 1, null })
        {
            var html = MarkdownRenderer.ToHtml(markdown, resolve);

            // Every element a browser would see, and every attribute on it, is
            // one of ours: the user's text can't add any. role and tabindex
            // are on the missing-link <span> so the keyboard can reach it; only
            // those exact values are allowed.
            foreach (Match element in Regex.Matches(html, "<([A-Za-z][A-Za-z0-9]*)([^>]*)>"))
            {
                Assert.Contains(element.Groups[1].Value, new[] { "p", "a", "span" });
                Assert.Matches("^(\\s+[a-z-]+=\"[^\"]*\")*$", element.Groups[2].Value);
                foreach (Match attribute in Regex.Matches(element.Groups[2].Value, "([a-z-]+)=\"([^\"]*)\""))
                {
                    var (name, value) = (attribute.Groups[1].Value, attribute.Groups[2].Value);
                    Assert.Contains(name, new[] { "class", "href", "title", "data-target", "role", "tabindex" });
                    if (name == "role")
                        Assert.Equal("button", value);
                    if (name == "tabindex")
                        Assert.Equal("0", value);
                }
            }
            Assert.DoesNotContain("href=\"javascript", html, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Hostile_text_is_shown_to_the_reader()
    {
        var html = MarkdownRenderer.ToHtml("[[<script>alert(1)</script>]]");

        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html);
    }
}
