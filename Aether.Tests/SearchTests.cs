using Aether.Services;

namespace Aether.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class SearchTests(TestDatabase db)
{
    private readonly NoteService notes = new(db);
    private readonly SearchService search = new(db);

    private async Task<int> NoteAsync(int user, string title, string content = "") =>
        (await notes.CreateWithContentAsync(user, null, title, content)).Id;

    private async Task<List<string>> TitlesFoundAsync(int user, string query) =>
        (await search.SearchAsync(user, query)).Select(r => r.Title).ToList();

    [Fact]
    public async Task Finds_notes_by_title_and_by_text()
    {
        var user = await db.AddUserAsync();
        var byTitle = await NoteAsync(user, "Garden plans");
        var byText = await NoteAsync(user, "Saturday", "Buy seeds for the garden.");
        await NoteAsync(user, "Unrelated", "Nothing here.");

        var results = await search.SearchAsync(user, "garden");

        Assert.Equal([byTitle, byText], results.Select(r => r.NoteId));
    }

    [Fact]
    public async Task Search_ignores_case()
    {
        var user = await db.AddUserAsync();
        await NoteAsync(user, "Zebra");

        Assert.Equal(["Zebra"], await TitlesFoundAsync(user, "zEBRA"));
    }

    [Fact]
    public async Task Every_word_is_required_in_the_title_or_the_text()
    {
        var user = await db.AddUserAsync();
        await NoteAsync(user, "Apple pie", "Needs a banana too.");
        await NoteAsync(user, "Apple crumble", "No other fruit.");
        await NoteAsync(user, "Smoothie", "apple and banana");

        Assert.Equal(["Apple pie", "Smoothie"], await TitlesFoundAsync(user, "banana apple"));
    }

    [Fact]
    public async Task Notes_with_every_word_in_the_title_come_first()
    {
        var user = await db.AddUserAsync();
        await NoteAsync(user, "Animals", "The zebra is striped.");
        await NoteAsync(user, "Zebra facts", "Stripes.");
        await NoteAsync(user, "Aardvark", "Not a zebra.");
        await NoteAsync(user, "A zebra", "");

        Assert.Equal(["A zebra", "Zebra facts", "Aardvark", "Animals"], await TitlesFoundAsync(user, "zebra"));
    }

    [Theory]
    [InlineData("100%", "Save 100% today", "Save 1000 today")]
    [InlineData("file_name", "the file_name here", "the filexname here")]
    [InlineData("[a-c]", "range [a-c] here", "just b here")]
    [InlineData("[draft]", "a [draft] note", "a d note")]
    [InlineData("back\\slash", "a back\\slash here", "a backslash here")]
    public async Task Wildcard_characters_are_matched_literally(string query, string matching, string notMatching)
    {
        var user = await db.AddUserAsync();
        await NoteAsync(user, "Matching", matching);
        await NoteAsync(user, "Not matching", notMatching);

        Assert.Equal(["Matching"], await TitlesFoundAsync(user, query));
    }

    [Fact]
    public async Task The_snippet_shows_the_text_around_the_match_on_one_line()
    {
        var user = await db.AddUserAsync();
        var before = string.Join("\n", Enumerable.Repeat("filler words here", 20));
        var after = string.Join("\n\n", Enumerable.Repeat("more filler text", 20));
        await NoteAsync(user, "Haystack", $"{before}\nthe needle is here\n{after}");

        var result = Assert.Single(await search.SearchAsync(user, "needle"));

        Assert.Contains("the needle is here", result.Snippet);
        Assert.StartsWith("…", result.Snippet);
        Assert.EndsWith("…", result.Snippet);
        Assert.DoesNotContain("\n", result.Snippet);
        Assert.DoesNotContain("  ", result.Snippet);
        Assert.InRange(result.Snippet.Length, 100, 170);
    }

    [Fact]
    public async Task A_short_text_is_the_whole_snippet()
    {
        var user = await db.AddUserAsync();
        await NoteAsync(user, "Short", "line one\nthe NEEDLE\n\n  line three");

        var result = Assert.Single(await search.SearchAsync(user, "needle"));

        Assert.Equal("line one the NEEDLE line three", result.Snippet);
    }

    [Fact]
    public async Task The_snippet_is_around_the_earliest_word()
    {
        var user = await db.AddUserAsync();
        var filler = new string('x', 400);
        await NoteAsync(user, "Two words", $"start {filler} later-word {filler} early-word");

        var result = Assert.Single(await search.SearchAsync(user, "early-word later-word"));

        Assert.Contains("later-word", result.Snippet);
        Assert.DoesNotContain("early-word", result.Snippet);
    }

    [Fact]
    public async Task The_snippet_is_empty_when_only_the_title_matched()
    {
        var user = await db.AddUserAsync();
        await NoteAsync(user, "Holiday ideas", "Beaches, mountains.");

        var result = Assert.Single(await search.SearchAsync(user, "holiday"));

        Assert.Equal("", result.Snippet);
    }

    [Fact]
    public async Task Trashed_notes_are_not_found()
    {
        var user = await db.AddUserAsync();
        var note = await NoteAsync(user, "Old idea", "secret sauce");
        await notes.TrashAsync(user, note);

        Assert.Empty(await search.SearchAsync(user, "secret"));
        Assert.Empty(await search.SearchAsync(user, "old"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\n\t")]
    public async Task An_empty_query_finds_nothing(string? query)
    {
        var user = await db.AddUserAsync();
        await NoteAsync(user, "Anything", "anything");

        Assert.Empty(await search.SearchAsync(user, query));
    }

    [Fact]
    public async Task Only_the_first_eight_words_count()
    {
        var user = await db.AddUserAsync();
        await NoteAsync(user, "Letters", "a b c d e f g h");

        // The ninth word isn't in the note, but it is beyond the limit.
        Assert.Single(await search.SearchAsync(user, "a b c d e f g h nowhere"));
    }

    [Fact]
    public async Task Max_limits_the_number_of_results()
    {
        var user = await db.AddUserAsync();
        await NoteAsync(user, "Note 1", "shared");
        await NoteAsync(user, "Note 2", "shared");
        await NoteAsync(user, "Note 3 shared");

        var results = await search.SearchAsync(user, "shared", max: 2);

        Assert.Equal(["Note 3 shared", "Note 1"], results.Select(r => r.Title));
    }
}
