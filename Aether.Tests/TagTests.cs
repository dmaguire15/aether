using Aether.Services;

namespace Aether.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class TagTests(TestDatabase db)
{
    private readonly FolderService folders = new(db);
    private readonly NoteService notes = new(db);
    private readonly TrashService trash = new(db);
    private readonly TagService tags = new(db);

    private async Task<int> NoteAsync(int user, string title, string content, int? folderId = null) =>
        (await notes.CreateWithContentAsync(user, folderId, title, content)).Id;

    private async Task<List<string>> TitlesTaggedAsync(int user, string tag) =>
        (await tags.GetNotesAsync(user, tag)).Select(n => n.Title).ToList();

    [Fact]
    public async Task Each_tag_is_listed_with_the_number_of_notes_carrying_it()
    {
        var user = await db.AddUserAsync();
        await NoteAsync(user, "One", "#b #a");
        await NoteAsync(user, "Two", "#a and #A again");
        await NoteAsync(user, "Three", "no tags");

        var result = await tags.GetTagsAsync(user);

        Assert.Equal([new TagCount("a", 2), new TagCount("b", 1)], result);
    }

    [Fact]
    public async Task Tags_are_listed_with_nested_tags_after_their_parent()
    {
        var user = await db.AddUserAsync();
        await NoteAsync(user, "One", "#projects #project/alpha #project #other");

        var result = await tags.GetTagsAsync(user);

        Assert.Equal(["other", "project", "project/alpha", "projects"], result.Select(t => t.Tag));
    }

    [Fact]
    public async Task A_tag_finds_its_notes_and_those_with_nested_tags()
    {
        var user = await db.AddUserAsync();
        await NoteAsync(user, "Kickoff", "#project");
        await NoteAsync(user, "Alpha notes", "#project/alpha");
        await NoteAsync(user, "Deep", "#project/alpha/design");
        await NoteAsync(user, "Plural", "#projects");
        await NoteAsync(user, "Elsewhere", "#other");

        Assert.Equal(["Alpha notes", "Deep", "Kickoff"], await TitlesTaggedAsync(user, "project"));
        Assert.Equal(["Alpha notes", "Deep"], await TitlesTaggedAsync(user, "project/alpha"));
        Assert.Equal(["Alpha notes", "Deep", "Kickoff"], await TitlesTaggedAsync(user, "#Project"));
        Assert.Empty(await TitlesTaggedAsync(user, "proj"));
        Assert.Empty(await TitlesTaggedAsync(user, ""));
    }

    [Fact]
    public async Task A_note_with_a_tag_and_a_nested_tag_is_listed_once()
    {
        var user = await db.AddUserAsync();
        await NoteAsync(user, "Both", "#project #project/alpha");

        Assert.Equal(["Both"], await TitlesTaggedAsync(user, "project"));
    }

    [Fact]
    public async Task A_tag_counts_the_notes_with_its_nested_tags_each_once()
    {
        var user = await db.AddUserAsync();
        await NoteAsync(user, "Kickoff", "#project");
        await NoteAsync(user, "Alpha notes", "#project/alpha");
        await NoteAsync(user, "Deep", "#project/alpha/design");
        await NoteAsync(user, "Both", "#project #project/alpha");
        await NoteAsync(user, "Plural", "#projects");

        var result = await tags.GetTagsAsync(user);

        Assert.Equal(
            [
                new TagCount("project", 4),
                new TagCount("project/alpha", 3),
                new TagCount("project/alpha/design", 1),
                new TagCount("projects", 1),
            ],
            result);
    }

    [Fact]
    public async Task Every_count_matches_the_number_of_notes_on_the_tag_page()
    {
        var user = await db.AddUserAsync();
        await NoteAsync(user, "One", "#a #a/b #c-d");
        await NoteAsync(user, "Two", "#a/b/c");
        await NoteAsync(user, "Three", "#a/b #a/x #c");
        await NoteAsync(user, "Four", "#c/d #a_b");
        var trashed = await NoteAsync(user, "Trashed", "#a #a/b/c #c");
        await notes.TrashAsync(user, trashed);

        foreach (var (tag, count) in await tags.GetTagsAsync(user))
            Assert.True(count == (await tags.GetNotesAsync(user, tag)).Count, $"#{tag}: count {count}");
    }

    [Fact]
    public async Task A_nested_tag_counts_without_its_parent_being_listed()
    {
        var user = await db.AddUserAsync();
        await NoteAsync(user, "Only nested", "#area/garden");

        Assert.Equal([new TagCount("area/garden", 1)], await tags.GetTagsAsync(user));
    }

    [Fact]
    public async Task An_underscore_in_a_tag_is_not_a_wildcard()
    {
        var user = await db.AddUserAsync();
        await NoteAsync(user, "Underscore", "#my_tag/x");
        await NoteAsync(user, "Letter", "#myxtag/x");

        Assert.Equal(["Underscore"], await TitlesTaggedAsync(user, "my_tag"));
    }

    [Fact]
    public async Task Tags_of_a_trashed_note_disappear_and_come_back_on_restore()
    {
        var user = await db.AddUserAsync();
        var note = await NoteAsync(user, "Temporary", "#temp");
        await NoteAsync(user, "Staying", "#temp");

        await notes.TrashAsync(user, note);

        Assert.Equal([new TagCount("temp", 1)], await tags.GetTagsAsync(user));
        Assert.Equal(["Staying"], await TitlesTaggedAsync(user, "temp"));

        await trash.RestoreNoteAsync(user, note);

        Assert.Equal([new TagCount("temp", 2)], await tags.GetTagsAsync(user));
        Assert.Equal(["Staying", "Temporary"], await TitlesTaggedAsync(user, "temp"));
    }

    [Fact]
    public async Task Tags_of_notes_in_a_trashed_folder_disappear_and_come_back_on_restore()
    {
        var user = await db.AddUserAsync();
        var folder = await folders.CreateAsync(user, null, "Archive");
        await NoteAsync(user, "Filed", "#filed", folder.Id);

        await folders.TrashAsync(user, folder.Id);

        Assert.Empty(await tags.GetTagsAsync(user));
        Assert.Empty(await TitlesTaggedAsync(user, "filed"));

        await trash.RestoreFolderAsync(user, folder.Id);

        Assert.Equal([new TagCount("filed", 1)], await tags.GetTagsAsync(user));
    }
}
