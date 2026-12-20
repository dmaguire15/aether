using Aether.Services;

namespace Aether.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class LinkTests(TestDatabase db)
{
    private readonly FolderService folders = new(db);
    private readonly NoteService notes = new(db);
    private readonly TrashService trash = new(db);
    private readonly LinkService links = new(db);

    private async Task<int> NoteAsync(int user, string title, string content = "", int? folderId = null) =>
        (await notes.CreateWithContentAsync(user, folderId, title, content)).Id;

    private async Task<List<int>> BacklinksAsync(int user, int noteId) =>
        (await links.GetBacklinksAsync(user, noteId)).Select(n => n.Id).ToList();

    [Fact]
    public async Task Notes_linking_to_a_note_are_its_backlinks()
    {
        var user = await db.AddUserAsync();
        var target = await NoteAsync(user, "Budget");
        var plain = await NoteAsync(user, "Monday", "See [[Budget]].");
        var aliased = await NoteAsync(user, "Annual", "The [[budget#Q1|first quarter]].");
        await NoteAsync(user, "Unrelated", "See [[Something else]].");

        Assert.Equal([aliased, plain], await BacklinksAsync(user, target));
    }

    [Fact]
    public async Task A_link_means_the_note_in_its_own_folder_first_then_the_oldest()
    {
        var user = await db.AddUserAsync();
        var work = await folders.CreateAsync(user, null, "Work");
        var home = await folders.CreateAsync(user, null, "Home");
        var other = await folders.CreateAsync(user, null, "Other");

        var topPlan = await NoteAsync(user, "Plan");
        var workPlan = await NoteAsync(user, "Plan", folderId: work.Id);
        var homePlan = await NoteAsync(user, "Plan", folderId: home.Id);

        var fromWork = await NoteAsync(user, "Work notes", "[[Plan]]", work.Id);
        var fromOther = await NoteAsync(user, "Other notes", "[[Plan]]", other.Id);
        var fromTop = await NoteAsync(user, "Top notes", "[[plan]]");

        Assert.Equal([fromWork], await BacklinksAsync(user, workPlan));
        Assert.Empty(await BacklinksAsync(user, homePlan));
        Assert.Equal([fromOther, fromTop], await BacklinksAsync(user, topPlan));
    }

    [Fact]
    public async Task A_note_linking_to_itself_is_not_its_own_backlink()
    {
        var user = await db.AddUserAsync();
        var note = await NoteAsync(user, "Loop", "See [[Loop]].");

        Assert.Empty(await BacklinksAsync(user, note));
        Assert.Empty((await links.GetGraphAsync(user)).Edges);
    }

    [Fact]
    public async Task A_trashed_note_is_neither_a_backlink_nor_linked_to()
    {
        var user = await db.AddUserAsync();
        var target = await NoteAsync(user, "Budget");
        var source = await NoteAsync(user, "Monday", "[[Budget]]");

        await notes.TrashAsync(user, source);
        Assert.Empty(await BacklinksAsync(user, target));

        await trash.RestoreNoteAsync(user, source);
        Assert.Equal([source], await BacklinksAsync(user, target));

        await notes.TrashAsync(user, target);
        Assert.Empty(await BacklinksAsync(user, target));
        var graph = await links.GetGraphAsync(user);
        Assert.Equal([source], graph.Nodes.Select(n => n.Id));
        Assert.Empty(graph.Edges);
    }

    [Fact]
    public async Task Links_follow_titles_not_ids()
    {
        var user = await db.AddUserAsync();
        var source = await NoteAsync(user, "Ideas", "Write up [[Later]].");

        // The note didn't exist when the link was written...
        var later = await NoteAsync(user, "Later");
        Assert.Equal([source], await BacklinksAsync(user, later));

        // ...and a rename takes it out of reach.
        await notes.RenameAsync(user, later, "Much later");
        Assert.Empty(await BacklinksAsync(user, later));
    }

    [Fact]
    public async Task The_graph_has_every_live_note_and_every_resolved_link_once()
    {
        var user = await db.AddUserAsync();
        var folder = await folders.CreateAsync(user, null, "Work");
        var a = await NoteAsync(user, "A", "[[B]] [[b]] [[B#Intro|see B]] [[C]] [[Nowhere]]");
        var b = await NoteAsync(user, "B", "Back to [[A]].", folder.Id);
        var c = await NoteAsync(user, "C");

        var graph = await links.GetGraphAsync(user);

        Assert.Equal(
            [new GraphNode(a, "A", null), new GraphNode(b, "B", folder.Id), new GraphNode(c, "C", null)],
            graph.Nodes);
        Assert.Equal(
            [new GraphEdge(a, b), new GraphEdge(a, c), new GraphEdge(b, a)],
            graph.Edges);
    }

    [Fact]
    public async Task An_empty_vault_has_an_empty_graph()
    {
        var user = await db.AddUserAsync();

        var graph = await links.GetGraphAsync(user);

        Assert.Empty(graph.Nodes);
        Assert.Empty(graph.Edges);
    }
}
