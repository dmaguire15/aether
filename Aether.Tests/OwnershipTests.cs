using Aether.Services;

namespace Aether.Tests;

// The one rule these tests exist for: a user can only reach their own data.
// Alice owns everything here; Bob tries each door.
[Collection(DatabaseCollection.Name)]
public sealed class OwnershipTests(TestDatabase db) : IDisposable
{
    private readonly FolderService folders = new(db);
    private readonly NoteService notes = new(db);
    private readonly TrashService trash = new(db);
    private readonly SearchService search = new(db);
    private readonly TagService tags = new(db);
    private readonly LinkService links = new(db);
    private readonly TestFileStorage store = new();

    public void Dispose() => store.Dispose();

    [Fact]
    public async Task Lists_contain_only_the_callers_own_items()
    {
        var alice = await db.AddUserAsync();
        var bob = await db.AddUserAsync();
        await folders.CreateAsync(alice, null, "Recipes");
        await notes.CreateAsync(alice, null, "Shopping");

        Assert.Empty(await folders.GetFoldersAsync(bob));
        Assert.Empty(await notes.GetSummariesAsync(bob));
        Assert.Single(await folders.GetFoldersAsync(alice));
        Assert.Single(await notes.GetSummariesAsync(alice));
    }

    [Fact]
    public async Task Another_users_folder_and_note_cannot_be_opened()
    {
        var alice = await db.AddUserAsync();
        var bob = await db.AddUserAsync();
        var folder = await folders.CreateAsync(alice, null, "Private");
        var note = await notes.CreateAsync(alice, folder.Id, "Secret");

        Assert.Null(await folders.GetFolderAsync(bob, folder.Id));
        Assert.Null(await notes.GetNoteAsync(bob, note.Id));
    }

    [Fact]
    public async Task Another_users_folder_cannot_be_changed()
    {
        var alice = await db.AddUserAsync();
        var bob = await db.AddUserAsync();
        var folder = await folders.CreateAsync(alice, null, "Private");

        Assert.False(await folders.RenameAsync(bob, folder.Id, "Mine now"));
        Assert.False(await folders.MoveAsync(bob, folder.Id, null));
        Assert.False(await folders.TrashAsync(bob, folder.Id));

        var after = await folders.GetFolderAsync(alice, folder.Id);
        Assert.Equal("Private", after?.Name);
    }

    [Fact]
    public async Task Another_users_note_cannot_be_changed()
    {
        var alice = await db.AddUserAsync();
        var bob = await db.AddUserAsync();
        var note = await notes.CreateAsync(alice, null, "Secret");

        Assert.False(await notes.RenameAsync(bob, note.Id, "Mine now"));
        Assert.False(await notes.MoveAsync(bob, note.Id, null));
        Assert.False(await notes.TrashAsync(bob, note.Id));
        var save = await notes.SaveContentAsync(bob, note.Id, "overwritten", note.RowVersion);
        Assert.Equal(SaveOutcome.Gone, save.Outcome);

        var after = await notes.GetNoteAsync(alice, note.Id);
        Assert.Equal("Secret", after?.Title);
        Assert.Equal("", after?.Content);
    }

    [Fact]
    public async Task Nothing_can_be_put_into_another_users_folder()
    {
        var alice = await db.AddUserAsync();
        var bob = await db.AddUserAsync();
        var alicesFolder = await folders.CreateAsync(alice, null, "Private");
        var bobsFolder = await folders.CreateAsync(bob, null, "Bob's folder");
        var bobsNote = await notes.CreateAsync(bob, null, "Bob's note");

        await Assert.ThrowsAsync<VaultRuleException>(() => folders.CreateAsync(bob, alicesFolder.Id, "Sneaky"));
        await Assert.ThrowsAsync<VaultRuleException>(() => notes.CreateAsync(bob, alicesFolder.Id, "Sneaky"));
        await Assert.ThrowsAsync<VaultRuleException>(() => folders.MoveAsync(bob, bobsFolder.Id, alicesFolder.Id));
        await Assert.ThrowsAsync<VaultRuleException>(() => notes.MoveAsync(bob, bobsNote.Id, alicesFolder.Id));
    }

    [Fact]
    public async Task Another_users_trash_cannot_be_seen_or_restored()
    {
        var alice = await db.AddUserAsync();
        var bob = await db.AddUserAsync();
        var folder = await folders.CreateAsync(alice, null, "Old");
        var note = await notes.CreateAsync(alice, null, "Old note");
        await folders.TrashAsync(alice, folder.Id);
        await notes.TrashAsync(alice, note.Id);

        Assert.Empty(await trash.GetItemsAsync(bob));
        Assert.False(await trash.RestoreFolderAsync(bob, folder.Id));
        Assert.False(await trash.RestoreNoteAsync(bob, note.Id));
        Assert.Equal(2, (await trash.GetItemsAsync(alice)).Count);
    }

    [Fact]
    public async Task Search_never_finds_another_users_notes()
    {
        var alice = await db.AddUserAsync();
        var bob = await db.AddUserAsync();
        await notes.CreateWithContentAsync(alice, null, "Secret plan", "the launch codes");
        await notes.CreateWithContentAsync(bob, null, "Bob's plan", "nothing secret");

        Assert.Empty(await search.SearchAsync(bob, "launch"));
        Assert.Equal(["Bob's plan"], (await search.SearchAsync(bob, "plan")).Select(r => r.Title));
        Assert.Equal(["Secret plan"], (await search.SearchAsync(alice, "plan")).Select(r => r.Title));
    }

    [Fact]
    public async Task Another_users_tags_cannot_be_seen()
    {
        var alice = await db.AddUserAsync();
        var bob = await db.AddUserAsync();
        await notes.CreateWithContentAsync(alice, null, "Diary", "#private #shared");
        await notes.CreateWithContentAsync(bob, null, "Bob's diary", "#shared");

        Assert.Equal([new TagCount("shared", 1)], await tags.GetTagsAsync(bob));
        Assert.Empty(await tags.GetNotesAsync(bob, "private"));
        Assert.Equal(["Bob's diary"], (await tags.GetNotesAsync(bob, "shared")).Select(n => n.Title));
        Assert.Equal(2, (await tags.GetTagsAsync(alice)).Count);
    }

    [Fact]
    public async Task Links_never_cross_from_one_user_to_another()
    {
        var alice = await db.AddUserAsync();
        var bob = await db.AddUserAsync();
        // Both have a note called "Budget", and a note linking to that title.
        var alicesBudget = await notes.CreateAsync(alice, null, "Budget");
        var alicesLink = await notes.CreateWithContentAsync(alice, null, "Monday", "[[Budget]]");
        var bobsBudget = await notes.CreateAsync(bob, null, "Budget");
        var bobsLink = await notes.CreateWithContentAsync(bob, null, "Tuesday", "[[Budget]]");
        // And Bob links to a title only Alice has.
        await notes.CreateAsync(alice, null, "Alice only");
        await notes.CreateWithContentAsync(bob, null, "Wednesday", "[[Alice only]]");

        Assert.Equal([alicesLink.Id], (await links.GetBacklinksAsync(alice, alicesBudget.Id)).Select(n => n.Id));
        Assert.Equal([bobsLink.Id], (await links.GetBacklinksAsync(bob, bobsBudget.Id)).Select(n => n.Id));
        Assert.Empty(await links.GetBacklinksAsync(bob, alicesBudget.Id));

        var bobsGraph = await links.GetGraphAsync(bob);
        Assert.Equal(["Budget", "Tuesday", "Wednesday"], bobsGraph.Nodes.Select(n => n.Title));
        Assert.Equal([new GraphEdge(bobsLink.Id, bobsBudget.Id)], bobsGraph.Edges);
    }

    // ----- Files -----

    [Fact]
    public async Task Another_users_files_cannot_be_listed_got_or_opened()
    {
        var alice = await db.AddUserAsync();
        var bob = await db.AddUserAsync();
        var files = store.CreateService(db);
        var file = await files.UploadAsync(alice, null, "passport.jpg", new MemoryStream([1, 2, 3]));

        Assert.Empty(await files.GetSummariesAsync(bob));
        Assert.Null(await files.GetAsync(bob, file.Id));
        Assert.Null(await files.OpenAsync(bob, file.Id));
        Assert.Equal(0, (await files.GetUsageAsync(bob)).UsedBytes);

        Assert.Single(await files.GetSummariesAsync(alice));
        Assert.Equal(3, (await files.GetUsageAsync(alice)).UsedBytes);
    }

    [Fact]
    public async Task Another_users_file_cannot_be_changed()
    {
        var alice = await db.AddUserAsync();
        var bob = await db.AddUserAsync();
        var files = store.CreateService(db);
        var file = await files.UploadAsync(alice, null, "passport.jpg", new MemoryStream([1, 2, 3]));

        Assert.False(await files.RenameAsync(bob, file.Id, "mine.jpg"));
        Assert.False(await files.MoveAsync(bob, file.Id, null));
        Assert.False(await files.TrashAsync(bob, file.Id));

        var after = await files.GetAsync(alice, file.Id);
        Assert.Equal("passport.jpg", after?.Name);
    }

    [Fact]
    public async Task Files_cannot_be_put_into_another_users_folder()
    {
        var alice = await db.AddUserAsync();
        var bob = await db.AddUserAsync();
        var files = store.CreateService(db);
        var alicesFolder = await folders.CreateAsync(alice, null, "Private");
        var bobsFile = await files.UploadAsync(bob, null, "bob.txt", new MemoryStream([1]));

        await Assert.ThrowsAsync<VaultRuleException>(() =>
            files.UploadAsync(bob, alicesFolder.Id, "sneaky.txt", new MemoryStream([1])));
        await Assert.ThrowsAsync<VaultRuleException>(() => files.MoveAsync(bob, bobsFile.Id, alicesFolder.Id));

        Assert.Single(store.FilesOf(bob));
        Assert.Empty(await files.GetSummariesAsync(alice));
    }

    [Fact]
    public async Task Another_users_trashed_file_cannot_be_seen_or_restored()
    {
        var alice = await db.AddUserAsync();
        var bob = await db.AddUserAsync();
        var files = store.CreateService(db);
        var file = await files.UploadAsync(alice, null, "old.txt", new MemoryStream([1]));
        await files.TrashAsync(alice, file.Id);

        Assert.Empty(await trash.GetItemsAsync(bob));
        Assert.False(await trash.RestoreFileAsync(bob, file.Id));
        Assert.Single(await trash.GetItemsAsync(alice));
    }
}
