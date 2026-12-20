using Aether.Services;

namespace Aether.Tests;

// Two devices editing the same note must never silently overwrite each other.
[Collection(DatabaseCollection.Name)]
public sealed class NoteSavingTests(TestDatabase db)
{
    private readonly NoteService notes = new(db);

    [Fact]
    public async Task Saving_stores_the_text_and_hands_back_a_new_version()
    {
        var user = await db.AddUserAsync();
        var note = await notes.CreateAsync(user, null, "Journal");

        var result = await notes.SaveContentAsync(user, note.Id, "# Monday", note.RowVersion);

        Assert.Equal(SaveOutcome.Saved, result.Outcome);
        Assert.NotEqual(note.RowVersion, result.Note!.RowVersion);
        Assert.Equal("# Monday", (await notes.GetNoteAsync(user, note.Id))?.Content);
    }

    [Fact]
    public async Task Saves_can_follow_one_another_using_each_new_version()
    {
        var user = await db.AddUserAsync();
        var note = await notes.CreateAsync(user, null, "Journal");

        var first = await notes.SaveContentAsync(user, note.Id, "one", note.RowVersion);
        var second = await notes.SaveContentAsync(user, note.Id, "two", first.Note!.RowVersion);

        Assert.Equal(SaveOutcome.Saved, second.Outcome);
    }

    [Fact]
    public async Task A_save_from_a_stale_copy_is_refused_and_returns_the_other_version()
    {
        var user = await db.AddUserAsync();
        var note = await notes.CreateAsync(user, null, "Journal");

        // The phone and the PC both open the note, then the phone saves first.
        var phone = await notes.SaveContentAsync(user, note.Id, "from the phone", note.RowVersion);
        var pc = await notes.SaveContentAsync(user, note.Id, "from the PC", note.RowVersion);

        Assert.Equal(SaveOutcome.Saved, phone.Outcome);
        Assert.Equal(SaveOutcome.Conflict, pc.Outcome);
        Assert.Equal("from the phone", pc.Note!.Content);
        Assert.Equal("from the phone", (await notes.GetNoteAsync(user, note.Id))?.Content);

        // Choosing "keep mine" means saving again on top of the other version.
        var keepMine = await notes.SaveContentAsync(user, note.Id, "from the PC", pc.Note.RowVersion);
        Assert.Equal(SaveOutcome.Saved, keepMine.Outcome);
    }

    [Fact]
    public async Task Renaming_also_moves_the_version_on()
    {
        var user = await db.AddUserAsync();
        var note = await notes.CreateAsync(user, null, "Journal");

        await notes.RenameAsync(user, note.Id, "Diary");
        var result = await notes.SaveContentAsync(user, note.Id, "text", note.RowVersion);

        // The editor handles this case itself: the text is unchanged, so it
        // adopts the new version and saves again without bothering the user.
        Assert.Equal(SaveOutcome.Conflict, result.Outcome);
        Assert.Equal("", result.Note!.Content);
    }

    [Fact]
    public async Task Saving_to_a_trashed_note_reports_it_gone()
    {
        var user = await db.AddUserAsync();
        var note = await notes.CreateAsync(user, null, "Journal");
        await notes.TrashAsync(user, note.Id);

        var result = await notes.SaveContentAsync(user, note.Id, "too late", note.RowVersion);

        Assert.Equal(SaveOutcome.Gone, result.Outcome);
    }

    [Fact]
    public async Task An_enormous_note_is_refused()
    {
        var user = await db.AddUserAsync();
        var note = await notes.CreateAsync(user, null, "Journal");
        var tooLong = new string('x', NoteService.MaxContentLength + 1);

        await Assert.ThrowsAsync<VaultRuleException>(
            () => notes.SaveContentAsync(user, note.Id, tooLong, note.RowVersion));
    }

    // ----- Keeping a version that would otherwise be lost -----

    [Fact]
    public async Task Create_with_content_makes_a_note_holding_the_text()
    {
        var user = await db.AddUserAsync();
        var folder = await new FolderService(db).CreateAsync(user, null, "Work");

        var note = await notes.CreateWithContentAsync(user, folder.Id, "Plan (my version)", "my text");

        var stored = await notes.GetNoteAsync(user, note.Id);
        Assert.Equal("Plan (my version)", stored!.Title);
        Assert.Equal("my text", stored.Content);
        Assert.Equal(folder.Id, stored.FolderId);
    }

    [Fact]
    public async Task Create_with_content_picks_a_free_title()
    {
        var user = await db.AddUserAsync();
        await notes.CreateWithContentAsync(user, null, "Plan (my version)", "one");

        var second = await notes.CreateWithContentAsync(user, null, "Plan (my version)", "two");

        Assert.Equal("Plan (my version) 2", second.Title);
    }

    [Fact]
    public async Task Create_with_content_refuses_someone_elses_folder()
    {
        var alice = await db.AddUserAsync();
        var bob = await db.AddUserAsync();
        var alicesFolder = await new FolderService(db).CreateAsync(alice, null, "Private");

        await Assert.ThrowsAsync<VaultRuleException>(
            () => notes.CreateWithContentAsync(bob, alicesFolder.Id, "Sneaky", "text"));
    }

    [Fact]
    public async Task Create_with_content_refuses_over_long_text()
    {
        var user = await db.AddUserAsync();
        var tooLong = new string('x', NoteService.MaxContentLength + 1);

        await Assert.ThrowsAsync<VaultRuleException>(
            () => notes.CreateWithContentAsync(user, null, "Big", tooLong));
    }
}
