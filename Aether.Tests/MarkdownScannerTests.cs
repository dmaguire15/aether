using Aether.Services;

namespace Aether.Tests;

// What counts as a #tag or a [[wiki link]]. The scanner and the preview share one
// parse, so these rules hold for both.
public class MarkdownScannerTests
{
    private static IReadOnlyList<string> Tags(string markdown) => MarkdownScanner.Scan(markdown).Tags;
    private static IReadOnlyList<string> Links(string markdown) => MarkdownScanner.Scan(markdown).LinkTargets;

    [Fact]
    public void Finds_tags_and_links()
    {
        var result = MarkdownScanner.Scan("Plan for #work, see [[Budget]] and [[Shopping list]].\n\n#ideas");

        Assert.Equal(["work", "ideas"], result.Tags);
        Assert.Equal(["Budget", "Shopping list"], result.LinkTargets);
    }

    [Fact]
    public void Null_and_empty_find_nothing()
    {
        Assert.Empty(Tags(""));
        Assert.Empty(MarkdownScanner.Scan(null).Tags);
        Assert.Empty(MarkdownScanner.Scan(null).LinkTargets);
    }

    // ----- Tags -----

    [Theory]
    [InlineData("#tag", "tag")]
    [InlineData("start #tag end", "tag")]
    [InlineData("#MixedCase", "mixedcase")]
    [InlineData("#project/alpha", "project/alpha")]
    [InlineData("#Project/Alpha/Beta", "project/alpha/beta")]
    [InlineData("#snake_case", "snake_case")]
    [InlineData("#kebab-case", "kebab-case")]
    [InlineData("#2024plan", "2024plan")]
    [InlineData("#café", "café")]
    [InlineData("#tag.", "tag")]
    [InlineData("#tag, more", "tag")]
    [InlineData("#tag!", "tag")]
    [InlineData("#tag?", "tag")]
    [InlineData("#tag's", "tag")]
    [InlineData("#todo-", "todo")]
    [InlineData("#a/b/", "a/b")]
    [InlineData("#a//b", "a")]
    [InlineData("(#tag)", "tag")]
    [InlineData("[#tag]", "tag")]
    [InlineData("{#tag}", "tag")]
    [InlineData("one,#tag", "tag")]
    [InlineData("one;#tag", "tag")]
    [InlineData("note:#tag", "tag")]
    [InlineData("\"#tag\"", "tag")]
    [InlineData("'#tag'", "tag")]
    [InlineData("**#bold**", "bold")]
    [InlineData("~~#struck~~", "struck")]
    [InlineData("# A heading with #tag", "tag")]
    [InlineData("## #only-tag", "only-tag")]
    [InlineData("- #in-a-list", "in-a-list")]
    [InlineData("> #quoted", "quoted")]
    [InlineData(">#quoted", "quoted")]
    [InlineData("first line\n#second-line", "second-line")]
    [InlineData("| a | #cell |\n|---|---|\n| 1 | 2 |", "cell")]
    [InlineData("|#cell|\n|---|\n|1|", "cell")]
    public void Finds_a_tag(string markdown, string expected)
    {
        Assert.Equal([expected], Tags(markdown));
    }

    [Theory]
    [InlineData("a#b")]
    [InlineData("C# is a language")]
    [InlineData("https://x.com/#top")]
    [InlineData("see https://x.com/#top")]
    [InlineData("see www.x.com/#top")]
    [InlineData("x.com/#top")]
    [InlineData("[x](https://x.com/#top)")]
    [InlineData("<https://x.com/#top>")]
    [InlineData("it&#39;s")]
    [InlineData("&#39;")]
    [InlineData("&#x27;")]
    [InlineData("#123")]
    [InlineData("#2024-01-01")]
    [InlineData("# Heading")]
    [InlineData("## Heading")]
    [InlineData("##double")]
    [InlineData("#")]
    [InlineData("#-")]
    [InlineData("#/tag")]
    [InlineData("#_")]
    [InlineData("\\#escaped")]
    [InlineData("`#code`")]
    [InlineData("some `code #tag` here")]
    [InlineData("```\n#fenced\n```")]
    [InlineData("    #indented-code")]
    [InlineData("[see #tag](https://x.com)")]
    [InlineData("![#alt](pic.png)")]
    public void Finds_no_tag(string markdown)
    {
        Assert.Empty(Tags(markdown));
    }

    [Fact]
    public void Each_tag_is_listed_once_in_lower_case()
    {
        Assert.Equal(["a", "b"], Tags("#a #A #b #a"));
    }

    [Fact]
    public void A_tag_longer_than_the_column_is_not_a_tag()
    {
        Assert.Single(Tags("#" + new string('a', 100)));
        Assert.Empty(Tags("#" + new string('a', 101)));
    }

    // ----- Wiki links -----

    [Theory]
    [InlineData("[[Note]]", "Note")]
    [InlineData("[[ Note ]]", "Note")]
    [InlineData("[[Note|shown text]]", "Note")]
    [InlineData("[[Note#Heading]]", "Note")]
    [InlineData("[[Note#Heading|shown text]]", "Note")]
    [InlineData("[[Note # Heading | shown ]]", "Note")]
    [InlineData("[[Note|]]", "Note")]
    [InlineData("[[Shopping list]]", "Shopping list")]
    [InlineData("before [[Note]] after", "Note")]
    [InlineData("**[[Note]]**", "Note")]
    [InlineData("[[[Note]]]", "Note")]
    [InlineData("# Heading [[Note]]", "Note")]
    [InlineData("| a | [[Note|shown]] |\n|---|---|\n| 1 | 2 |", "Note")]
    public void Finds_a_link(string markdown, string expected)
    {
        Assert.Equal([expected], Links(markdown));
    }

    [Theory]
    [InlineData("[[]]")]
    [InlineData("[[ ]]")]
    [InlineData("[[|x]]")]
    [InlineData("[[ |x]]")]
    [InlineData("[[#Heading]]")]
    [InlineData("[[one\ntwo]]")]
    [InlineData("[[a [b] c]]")]
    [InlineData("[[a]b]]")]
    [InlineData("[[unclosed")]
    [InlineData("[[unclosed]")]
    [InlineData("[single]")]
    [InlineData("\\[[escaped]]")]
    [InlineData("`[[code]]`")]
    [InlineData("```\n[[fenced]]\n```")]
    [InlineData("    [[indented]]")]
    [InlineData("[see [[Note]]](https://x.com)")]
    public void Finds_no_link(string markdown)
    {
        Assert.Empty(Links(markdown));
    }

    [Fact]
    public void Each_target_is_listed_once_ignoring_case_as_first_written()
    {
        Assert.Equal(["Note", "Other"], Links("[[Note]] [[note]] [[NOTE|x]] [[Note#h]] [[Other]]"));
    }

    [Fact]
    public void A_target_longer_than_the_column_is_left_out()
    {
        Assert.Single(Links("[[" + new string('x', 255) + "]]"));
        Assert.Empty(Links("[[" + new string('x', 256) + "]]"));
    }
}
