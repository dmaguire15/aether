using Aether.Services;

namespace Aether.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class TrashTests(TestDatabase db)
{
    private readonly FolderService folders = new(db);
    private readonly NoteService notes = new(db);
    private readonly TrashService trash = new(db);

    [Fact]
    public async Task A_trashed_note_disappears_and_comes_back_on_restore()
    {
        var user = await db.AddUserAsync();
        var note = await notes.CreateAsync(user, null, "Ideas");

        Assert.True(await notes.TrashAsync(user, note.Id));
        Assert.Null(await notes.GetNoteAsync(user, note.Id));
        Assert.Empty(await notes.GetSummariesAsync(user));

        Assert.True(await trash.RestoreNoteAsync(user, note.Id));
        Assert.NotNull(await notes.GetNoteAsync(user, note.Id));
        Assert.Empty(await trash.GetItemsAsync(user));
    }

    [Fact]
    public async Task Trashing_a_folder_takes_everything_inside_with_it_as_one_item()
    {
        var user = await db.AddUserAsync();
        var keep = await notes.CreateAsync(user, null, "Keep me");
        var top = await folders.CreateAsync(user, null, "Project");
        var inner = await folders.CreateAsync(user, top.Id, "Drafts");
        var topNote = await notes.CreateAsync(user, top.Id, "Plan");
        var innerNote = await notes.CreateAsync(user, inner.Id, "Draft 1");

        Assert.True(await folders.TrashAsync(user, top.Id));

        Assert.Empty(await folders.GetFoldersAsync(user));
        Assert.Equal([keep.Id], (await notes.GetSummariesAsync(user)).Select(n => n.Id));
        Assert.Null(await notes.GetNoteAsync(user, topNote.Id));
        Assert.Null(await notes.GetNoteAsync(user, innerNote.Id));

        var item = Assert.Single(await trash.GetItemsAsync(user));
        Assert.Equal((TrashKind.Folder, top.Id, "Project"), (item.Kind, item.Id, item.Name));
    }

    [Fact]
    public async Task Restoring_a_folder_brings_back_what_went_in_with_it_and_nothing_else()
    {
        var user = await db.AddUserAsync();
        var top = await folders.CreateAsync(user, null, "Project");
        var inner = await folders.CreateAsync(user, top.Id, "Drafts");
        var innerNote = await notes.CreateAsync(user, inner.Id, "Draft 1");
        var binnedEarlier = await notes.CreateAsync(user, top.Id, "Scrapped");

        // This note was thrown away on its own, before the folder was.
        await notes.TrashAsync(user, binnedEarlier.Id);
        await Task.Delay(5);
        await folders.TrashAsync(user, top.Id);

        Assert.True(await trash.RestoreFolderAsync(user, top.Id));

        Assert.Equal(2, (await folders.GetFoldersAsync(user)).Count);
        Assert.NotNull(await notes.GetNoteAsync(user, innerNote.Id));
        Assert.Null(await notes.GetNoteAsync(user, binnedEarlier.Id));
        var left = Assert.Single(await trash.GetItemsAsync(user));
        Assert.Equal("Scrapped", left.Name);
    }

    [Fact]
    public async Task A_trashed_name_can_be_reused_and_the_restored_item_is_renamed()
    {
        var user = await db.AddUserAsync();
        var oldNote = await notes.CreateAsync(user, null, "Budget");
        var oldFolder = await folders.CreateAsync(user, null, "Taxes");
        await notes.TrashAsync(user, oldNote.Id);
        await folders.TrashAsync(user, oldFolder.Id);

        await notes.CreateAsync(user, null, "Budget");
        await folders.CreateAsync(user, null, "Taxes");
        await trash.RestoreNoteAsync(user, oldNote.Id);
        await trash.RestoreFolderAsync(user, oldFolder.Id);

        Assert.Equal("Budget (restored)", (await notes.GetNoteAsync(user, oldNote.Id))?.Title);
        Assert.Equal("Taxes (restored)", (await folders.GetFolderAsync(user, oldFolder.Id))?.Name);
    }

    [Fact]
    public async Task A_note_whose_folder_is_gone_is_restored_to_the_top_level()
    {
        var user = await db.AddUserAsync();
        var folder = await folders.CreateAsync(user, null, "Temp");
        var note = await notes.CreateAsync(user, folder.Id, "Loose");
        await notes.TrashAsync(user, note.Id);
        await Task.Delay(5);
        await folders.TrashAsync(user, folder.Id);

        Assert.True(await trash.RestoreNoteAsync(user, note.Id));

        Assert.Null((await notes.GetNoteAsync(user, note.Id))?.FolderId);
    }
}
