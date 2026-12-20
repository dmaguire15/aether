using Aether.Services;

namespace Aether.Tests;

// The one rule these tests exist for: a user can only reach their own data.
// Alice owns everything here; Bob tries each door.
[Collection(DatabaseCollection.Name)]
public sealed class OwnershipTests(TestDatabase db)
{
    private readonly FolderService folders = new(db);
    private readonly NoteService notes = new(db);
    private readonly TrashService trash = new(db);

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
}
