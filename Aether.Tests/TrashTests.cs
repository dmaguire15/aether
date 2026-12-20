using Aether.Services;

namespace Aether.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class TrashTests(TestDatabase db) : IDisposable
{
    private readonly FolderService folders = new(db);
    private readonly NoteService notes = new(db);
    private readonly TrashService trash = new(db);
    private readonly TestFileStorage store = new();

    public void Dispose() => store.Dispose();

    private static MemoryStream SomeBytes() => new([1, 2, 3]);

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

    // ----- Files -----

    [Fact]
    public async Task A_trashed_file_is_listed_once_and_comes_back_on_restore()
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db);
        var file = await files.UploadAsync(user, null, "scan.pdf", SomeBytes());

        Assert.True(await files.TrashAsync(user, file.Id));

        var item = Assert.Single(await trash.GetItemsAsync(user));
        Assert.Equal((TrashKind.File, file.Id, "scan.pdf"), (item.Kind, item.FileId, item.Name));
        Assert.Equal($"File:{file.Id}", item.Key);

        Assert.True(await trash.RestoreFileAsync(user, file.Id));
        Assert.Equal("scan.pdf", (await files.GetAsync(user, file.Id))?.Name);
        Assert.Empty(await trash.GetItemsAsync(user));
        Assert.False(await trash.RestoreFileAsync(user, file.Id));
    }

    [Fact]
    public async Task Trashing_a_folder_takes_its_files_along_and_restoring_brings_them_back()
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db);
        var top = await folders.CreateAsync(user, null, "Trip");
        var inner = await folders.CreateAsync(user, top.Id, "Day 1");
        var topFile = await files.UploadAsync(user, top.Id, "map.png", SomeBytes());
        var innerFile = await files.UploadAsync(user, inner.Id, "beach.jpg", SomeBytes());
        var outside = await files.UploadAsync(user, null, "keep.txt", SomeBytes());

        Assert.True(await folders.TrashAsync(user, top.Id));

        Assert.Equal([outside.Id], (await files.GetSummariesAsync(user)).Select(f => f.Id));
        var item = Assert.Single(await trash.GetItemsAsync(user));
        Assert.Equal((TrashKind.Folder, top.Id), (item.Kind, item.Id));

        Assert.True(await trash.RestoreFolderAsync(user, top.Id));

        Assert.NotNull(await files.GetAsync(user, topFile.Id));
        Assert.NotNull(await files.GetAsync(user, innerFile.Id));
        Assert.Empty(await trash.GetItemsAsync(user));
    }

    [Fact]
    public async Task A_file_trashed_before_its_folder_stays_in_the_trash_when_the_folder_comes_back()
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db);
        var folder = await folders.CreateAsync(user, null, "Trip");
        var early = await files.UploadAsync(user, folder.Id, "blurry.jpg", SomeBytes());
        var later = await files.UploadAsync(user, folder.Id, "good.jpg", SomeBytes());
        await files.TrashAsync(user, early.Id);
        await Task.Delay(5);
        await folders.TrashAsync(user, folder.Id);

        // Two lines: the folder (with good.jpg inside), and blurry.jpg on its own.
        Assert.Equal(2, (await trash.GetItemsAsync(user)).Count);

        await trash.RestoreFolderAsync(user, folder.Id);

        Assert.NotNull(await files.GetAsync(user, later.Id));
        Assert.Null(await files.GetAsync(user, early.Id));
        var left = Assert.Single(await trash.GetItemsAsync(user));
        Assert.Equal(early.Id, left.FileId);
    }

    [Fact]
    public async Task A_restored_file_whose_name_was_taken_is_renamed_before_the_extension()
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db);
        var old = await files.UploadAsync(user, null, "photo.jpg", SomeBytes());
        await files.TrashAsync(user, old.Id);
        await files.UploadAsync(user, null, "photo.jpg", SomeBytes());
        await files.UploadAsync(user, null, "photo (restored).jpg", SomeBytes());

        Assert.True(await trash.RestoreFileAsync(user, old.Id));

        Assert.Equal("photo (restored) 2.jpg", (await files.GetAsync(user, old.Id))?.Name);
    }

    [Fact]
    public async Task A_file_whose_folder_is_gone_is_restored_to_the_top_level()
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db);
        var folder = await folders.CreateAsync(user, null, "Temp");
        var file = await files.UploadAsync(user, folder.Id, "loose.txt", SomeBytes());
        await files.TrashAsync(user, file.Id);
        await Task.Delay(5);
        await folders.TrashAsync(user, folder.Id);

        Assert.True(await trash.RestoreFileAsync(user, file.Id));

        var restored = await files.GetAsync(user, file.Id);
        Assert.NotNull(restored);
        Assert.Null(restored.FolderId);
    }

    [Fact]
    public async Task Items_of_every_kind_have_different_keys()
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db);
        var folder = await folders.CreateAsync(user, null, "F");
        var note = await notes.CreateAsync(user, null, "N");
        var a = await files.UploadAsync(user, null, "a.txt", SomeBytes());
        var b = await files.UploadAsync(user, null, "b.txt", SomeBytes());
        await folders.TrashAsync(user, folder.Id);
        await notes.TrashAsync(user, note.Id);
        await files.TrashAsync(user, a.Id);
        await files.TrashAsync(user, b.Id);

        var items = await trash.GetItemsAsync(user);

        Assert.Equal(4, items.Count);
        Assert.Equal(4, items.Select(i => i.Key).Distinct().Count());
    }
}
