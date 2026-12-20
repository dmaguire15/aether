using Aether.Services;

namespace Aether.Tests;

// The one rule these tests exist for: a user can only reach their own data.
public sealed class OwnershipTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    private readonly FolderService folders = new(db);
    private readonly NoteService notes = new(db);

    [Fact]
    public async Task Folder_list_contains_only_the_callers_folders()
    {
        var alice = await db.AddUserAsync("alice-list@example.com");
        var bob = await db.AddUserAsync("bob-list@example.com");
        await db.AddFolderAsync(alice, "Alice's recipes");
        await db.AddFolderAsync(bob, "Bob's taxes");

        var result = await folders.GetFoldersAsync(alice);

        Assert.Equal(["Alice's recipes"], result.Select(f => f.Name));
    }

    [Fact]
    public async Task Another_users_folder_cannot_be_opened_by_id()
    {
        var alice = await db.AddUserAsync("alice-folder@example.com");
        var bob = await db.AddUserAsync("bob-folder@example.com");
        var bobsFolder = await db.AddFolderAsync(bob, "Private");

        Assert.Null(await folders.GetFolderAsync(alice, bobsFolder.Id));
        Assert.NotNull(await folders.GetFolderAsync(bob, bobsFolder.Id));
    }

    [Fact]
    public async Task Note_list_contains_only_the_callers_notes()
    {
        var alice = await db.AddUserAsync("alice-notes@example.com");
        var bob = await db.AddUserAsync("bob-notes@example.com");
        await db.AddNoteAsync(alice, folderId: null, "Alice's note");
        await db.AddNoteAsync(bob, folderId: null, "Bob's note");

        var result = await notes.GetNotesInFolderAsync(alice, folderId: null);

        Assert.Equal(["Alice's note"], result.Select(n => n.Title));
    }

    [Fact]
    public async Task Notes_in_another_users_folder_are_not_listed()
    {
        var alice = await db.AddUserAsync("alice-peek@example.com");
        var bob = await db.AddUserAsync("bob-peek@example.com");
        var bobsFolder = await db.AddFolderAsync(bob, "Journal");
        await db.AddNoteAsync(bob, bobsFolder.Id, "Monday");

        Assert.Empty(await notes.GetNotesInFolderAsync(alice, bobsFolder.Id));
        Assert.Single(await notes.GetNotesInFolderAsync(bob, bobsFolder.Id));
    }

    [Fact]
    public async Task Another_users_note_cannot_be_opened_by_id()
    {
        var alice = await db.AddUserAsync("alice-note@example.com");
        var bob = await db.AddUserAsync("bob-note@example.com");
        var bobsNote = await db.AddNoteAsync(bob, folderId: null, "Secret");

        Assert.Null(await notes.GetNoteAsync(alice, bobsNote.Id));
        Assert.NotNull(await notes.GetNoteAsync(bob, bobsNote.Id));
    }

    [Fact]
    public async Task Trashed_folders_and_notes_are_hidden()
    {
        var alice = await db.AddUserAsync("alice-trash@example.com");
        var trashedFolder = await db.AddFolderAsync(alice, "Old", trashed: true);
        var trashedNote = await db.AddNoteAsync(alice, folderId: null, "Old note", trashed: true);

        Assert.Empty(await folders.GetFoldersAsync(alice));
        Assert.Null(await folders.GetFolderAsync(alice, trashedFolder.Id));
        Assert.Empty(await notes.GetNotesInFolderAsync(alice, folderId: null));
        Assert.Null(await notes.GetNoteAsync(alice, trashedNote.Id));
    }

    [Fact]
    public async Task A_trashed_folder_does_not_block_reusing_its_name()
    {
        var alice = await db.AddUserAsync("alice-reuse@example.com");
        await db.AddFolderAsync(alice, "Projects", trashed: true);

        await db.AddFolderAsync(alice, "Projects");

        await Assert.ThrowsAsync<Microsoft.EntityFrameworkCore.DbUpdateException>(
            () => db.AddFolderAsync(alice, "Projects"));
    }
}
