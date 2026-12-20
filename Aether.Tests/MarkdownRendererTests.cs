using Aether.Services;

namespace Aether.Tests;

public class MarkdownRendererTests
{
    [Fact]
    public void Heading_bold_and_list_render()
    {
        var html = MarkdownRenderer.ToHtml("# Title\n\nsome **bold** text\n\n- one\n- two\n");

        Assert.Contains("<h1", html);
        Assert.Contains("Title</h1>", html);
        Assert.Contains("<strong>bold</strong>", html);
        Assert.Contains("<ul>", html);
        Assert.Contains("<li>one</li>", html);
    }

    [Fact]
    public void Headings_get_ids()
    {
        Assert.Contains("id=\"my-heading\"", MarkdownRenderer.ToHtml("## My heading"));
    }

    [Fact]
    public void Null_and_empty_give_empty_string()
    {
        Assert.Equal("", MarkdownRenderer.ToHtml(null));
        Assert.Equal("", MarkdownRenderer.ToHtml(""));
    }

    [Fact]
    public void Pipe_table_renders_as_table()
    {
        var html = MarkdownRenderer.ToHtml("| a | b |\n|---|---|\n| 1 | 2 |\n");

        Assert.Contains("<table>", html);
        Assert.Contains("<td>1</td>", html);
    }

    [Fact]
    public void Task_list_renders_checkboxes()
    {
        var html = MarkdownRenderer.ToHtml("- [x] done\n- [ ] todo\n");

        Assert.Contains("type=\"checkbox\"", html);
        Assert.Contains("checked=\"checked\"", html);
    }

    [Fact]
    public void Strikethrough_renders()
    {
        Assert.Contains("<del>gone</del>", MarkdownRenderer.ToHtml("~~gone~~"));
    }

    [Fact]
    public void Raw_script_tag_is_not_passed_through()
    {
        var html = MarkdownRenderer.ToHtml("hello <script>alert(1)</script>");

        Assert.DoesNotContain("<script", html);
        Assert.Contains("&lt;script", html);
    }

    [Fact]
    public void Raw_script_block_is_not_passed_through()
    {
        var html = MarkdownRenderer.ToHtml("<script>\nalert(1)\n</script>\n\n<div onclick=\"x()\">hi</div>");

        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("<div", html);
    }

    [Fact]
    public void Raw_img_onerror_is_not_passed_through()
    {
        var html = MarkdownRenderer.ToHtml("<img src=x onerror=alert(1)>");

        Assert.DoesNotContain("<img", html);
        Assert.Contains("&lt;img", html);
    }

    [Theory]
    [InlineData("[x](javascript:alert(1))")]
    [InlineData("[x](JaVaScRiPt:alert(1))")]
    [InlineData("[x](<  javascript:alert(1)>)")]
    [InlineData("[x](<\tjavascript:alert(1)>)")]
    [InlineData("[x](java&#9;script:alert(1))")]
    [InlineData("[x](java&#10;script:alert(1))")]
    [InlineData("[x](&#106;avascript:alert(1))")]
    [InlineData("[x](vbscript:msgbox(1))")]
    [InlineData("[x](data:text/html;base64,PHNjcmlwdD5hbGVydCgxKTwvc2NyaXB0Pg==)")]
    [InlineData("[x](file:///c:/secret.txt)")]
    [InlineData("<javascript:alert(1)>")]
    [InlineData("[x][ref]\n\n[ref]: javascript:alert(1)")]
    public void Dangerous_link_addresses_are_neutralised(string markdown)
    {
        var html = MarkdownRenderer.ToHtml(markdown);

        Assert.DoesNotContain("javascript", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("vbscript", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("data:", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("file:", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Dangerous_link_becomes_hash()
    {
        Assert.Contains("href=\"#\"", MarkdownRenderer.ToHtml("[x](javascript:alert(1))"));
    }

    [Theory]
    [InlineData("![x](javascript:alert(1))")]
    [InlineData("![x](JAVASCRIPT:alert(1))")]
    [InlineData("![x](data:image/svg+xml;base64,AAAA)")]
    [InlineData("![x](mailto:a@b.com)")]
    public void Dangerous_image_addresses_are_neutralised(string markdown)
    {
        var html = MarkdownRenderer.ToHtml(markdown);

        Assert.DoesNotContain("javascript", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("data:", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("mailto:", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("src=\"#\"", html);
    }

    [Fact]
    public void Attribute_syntax_does_not_produce_an_attribute()
    {
        var html = MarkdownRenderer.ToHtml("# Title {onclick=alert(1)}\n\n[x](http://a.com){onclick=alert(1)}");

        Assert.DoesNotContain("onclick=", html.Replace("{onclick=", ""));
        Assert.DoesNotContain(" onclick", html);
    }

    [Theory]
    [InlineData("[x](http://example.com/a?b=1)", "http://example.com/a?b=1")]
    [InlineData("[x](https://example.com/a:b)", "https://example.com/a:b")]
    [InlineData("[x](HTTPS://example.com)", "HTTPS://example.com")]
    [InlineData("[x](mailto:a@example.com)", "mailto:a@example.com")]
    [InlineData("[x](other-note.md)", "other-note.md")]
    [InlineData("[x](/folder/note)", "/folder/note")]
    [InlineData("[x](#section)", "#section")]
    [InlineData("[x](?q=a:b)", "?q=a:b")]
    [InlineData("[x](./a:b)", "./a:b")]
    [InlineData("[x](../up)", "../up")]
    [InlineData("<https://example.com>", "https://example.com")]
    public void Normal_links_survive(string markdown, string expectedHref)
    {
        Assert.Contains($"href=\"{expectedHref}\"", MarkdownRenderer.ToHtml(markdown));
    }

    [Fact]
    public void Bare_urls_become_links()
    {
        Assert.Contains("href=\"https://example.com\"", MarkdownRenderer.ToHtml("see https://example.com now"));
    }

    [Fact]
    public void Normal_images_survive()
    {
        var html = MarkdownRenderer.ToHtml("![pic](https://example.com/a.png) ![local](/img/b.png)");

        Assert.Contains("src=\"https://example.com/a.png\"", html);
        Assert.Contains("src=\"/img/b.png\"", html);
    }

    [Theory]
    [InlineData("[x](http://example.com)")]
    [InlineData("[x](https://example.com/a?b=1)")]
    [InlineData("<https://example.com>")]
    [InlineData("see https://example.com now")]
    public void Web_links_open_in_a_new_tab(string markdown)
    {
        var html = MarkdownRenderer.ToHtml(markdown);

        Assert.Contains("target=\"_blank\"", html);
        Assert.Contains("rel=\"noopener noreferrer\"", html);
    }

    [Theory]
    [InlineData("[x](other-note.md)")]
    [InlineData("[x](/folder/note)")]
    [InlineData("[x](#heading)")]
    [InlineData("[x](mailto:a@example.com)")]
    [InlineData("<a@example.com>")]
    [InlineData("[x](javascript:alert(1))")]
    [InlineData("<javascript:alert(1)>")]
    [InlineData("![pic](https://example.com/a.png)")]
    public void Other_links_are_left_alone(string markdown)
    {
        var html = MarkdownRenderer.ToHtml(markdown);

        Assert.DoesNotContain("target=", html);
        Assert.DoesNotContain("rel=", html);
    }
}
