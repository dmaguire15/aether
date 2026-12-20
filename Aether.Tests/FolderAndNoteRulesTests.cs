using Aether.Services;

namespace Aether.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class FolderAndNoteRulesTests(TestDatabase db)
{
    private readonly FolderService folders = new(db);
    private readonly NoteService notes = new(db);

    [Fact]
    public async Task New_items_without_a_name_get_the_first_free_default()
    {
        var user = await db.AddUserAsync();

        Assert.Equal("New folder", (await folders.CreateAsync(user, null)).Name);
        Assert.Equal("New folder 2", (await folders.CreateAsync(user, null)).Name);
        Assert.Equal("Untitled", (await notes.CreateAsync(user, null)).Title);
        Assert.Equal("Untitled 2", (await notes.CreateAsync(user, null)).Title);
    }

    [Fact]
    public async Task Two_folders_in_the_same_place_cannot_share_a_name()
    {
        var user = await db.AddUserAsync();
        var parent = await folders.CreateAsync(user, null, "Work");
        await folders.CreateAsync(user, parent.Id, "Plans");
        var other = await folders.CreateAsync(user, parent.Id, "Ideas");

        await Assert.ThrowsAsync<VaultRuleException>(() => folders.CreateAsync(user, parent.Id, "plans"));
        await Assert.ThrowsAsync<VaultRuleException>(() => folders.RenameAsync(user, other.Id, "Plans"));

        // The same name somewhere else is fine.
        await folders.CreateAsync(user, null, "Plans");
    }

    [Fact]
    public async Task Two_notes_in_the_same_folder_cannot_share_a_title()
    {
        var user = await db.AddUserAsync();
        var folder = await folders.CreateAsync(user, null, "Work");
        await notes.CreateAsync(user, folder.Id, "Agenda");
        var elsewhere = await notes.CreateAsync(user, null, "Agenda");

        await Assert.ThrowsAsync<VaultRuleException>(() => notes.CreateAsync(user, folder.Id, "Agenda"));
        await Assert.ThrowsAsync<VaultRuleException>(() => notes.MoveAsync(user, elsewhere.Id, folder.Id));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a/b")]
    [InlineData("what?")]
    [InlineData("ends with dot.")]
    public async Task Names_that_could_not_be_file_names_are_refused(string name)
    {
        var user = await db.AddUserAsync();

        await Assert.ThrowsAsync<VaultRuleException>(() => folders.CreateAsync(user, null, name));
        await Assert.ThrowsAsync<VaultRuleException>(() => notes.CreateAsync(user, null, name));
    }

    [Fact]
    public async Task Names_are_trimmed()
    {
        var user = await db.AddUserAsync();

        var note = await notes.CreateAsync(user, null, "  Groceries  ");

        Assert.Equal("Groceries", note.Title);
    }

    [Fact]
    public async Task A_folder_cannot_be_moved_inside_itself_or_its_own_subfolders()
    {
        var user = await db.AddUserAsync();
        var top = await folders.CreateAsync(user, null, "Top");
        var middle = await folders.CreateAsync(user, top.Id, "Middle");
        var bottom = await folders.CreateAsync(user, middle.Id, "Bottom");

        await Assert.ThrowsAsync<VaultRuleException>(() => folders.MoveAsync(user, top.Id, top.Id));
        await Assert.ThrowsAsync<VaultRuleException>(() => folders.MoveAsync(user, top.Id, bottom.Id));

        // Moving up and out is allowed.
        Assert.True(await folders.MoveAsync(user, bottom.Id, null));
        Assert.Null((await folders.GetFolderAsync(user, bottom.Id))?.ParentId);
    }

    [Fact]
    public async Task Renaming_and_moving_a_note_take_effect()
    {
        var user = await db.AddUserAsync();
        var folder = await folders.CreateAsync(user, null, "Archive");
        var note = await notes.CreateAsync(user, null, "Draft");

        Assert.True(await notes.RenameAsync(user, note.Id, "Final"));
        Assert.True(await notes.MoveAsync(user, note.Id, folder.Id));

        var after = await notes.GetNoteAsync(user, note.Id);
        Assert.Equal("Final", after?.Title);
        Assert.Equal(folder.Id, after?.FolderId);
    }
}
