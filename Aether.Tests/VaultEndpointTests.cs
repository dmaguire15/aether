using System.Net;
using System.Net.Http.Json;
using Aether.Api;

namespace Aether.Tests;

// The read-only views: /me, /tree, /search, /tags, /graph.
[Collection(AppCollection.Name)]
public sealed class VaultEndpointTests(AetherApp app)
{
    private static Task<T?> GetAsync<T>(HttpClient client, string url) =>
        client.GetFromJsonAsync<T>(url, ApiTestHelpers.Json);

    [Fact]
    public async Task Me_says_who_is_signed_in()
    {
        var account = await app.CreateAccountAsync();

        var me = await GetAsync<MeResponse>(app.CreateClientFor(account.Id), "/api/v1/me");

        Assert.Equal(new MeResponse(account.Id, account.Email), me);
    }

    [Fact]
    public async Task The_tree_has_every_folder_note_and_file_without_note_text()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var folder = await client.CreateFolderAsync("Folder");
        var inner = await client.CreateFolderAsync("Inner", folder.Id);
        var note = await client.CreateNoteAsync("Note", inner.Id, "secret text");
        var top = await client.CreateNoteAsync("Top");
        var file = await client.UploadAsync("photo.png", [1, 2, 3], folder.Id);
        var trashed = await client.CreateNoteAsync("Trashed");
        await client.DeleteAsync($"/api/v1/notes/{trashed.Id}");

        var json = await client.GetStringAsync("/api/v1/tree");
        var tree = await client.GetTreeAsync();

        Assert.Equal([new FolderResponse(folder.Id, null, "Folder"), new FolderResponse(inner.Id, folder.Id, "Inner")], tree.Folders);
        Assert.Equal([new NoteSummaryResponse(note.Id, inner.Id, "Note"), new NoteSummaryResponse(top.Id, null, "Top")], tree.Notes);
        Assert.Equal([file], tree.Files);
        Assert.DoesNotContain("secret text", json);
    }

    [Fact]
    public async Task An_empty_vault_has_an_empty_tree()
    {
        var user = await app.Database.AddUserAsync();

        var json = await app.CreateClientFor(user).GetStringAsync("/api/v1/tree");

        Assert.Equal("{\"folders\":[],\"notes\":[],\"files\":[]}", json);
    }

    [Fact]
    public async Task Search_finds_notes_by_title_and_text()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var inText = await client.CreateNoteAsync("Shopping", content: "Buy apples and pears");
        var inTitle = await client.CreateNoteAsync("Apples", content: "Varieties");
        await client.CreateNoteAsync("Other", content: "Nothing");

        var hits = await GetAsync<List<SearchHitResponse>>(client, "/api/v1/search?q=apples");

        // Title matches first.
        Assert.Equal([inTitle.Id, inText.Id], hits!.Select(h => h.NoteId));
        Assert.Equal("Buy apples and pears", hits![1].Snippet);
        Assert.Empty((await GetAsync<List<SearchHitResponse>>(client, "/api/v1/search?q="))!);
        Assert.Empty((await GetAsync<List<SearchHitResponse>>(client, "/api/v1/search"))!);
        Assert.Single((await GetAsync<List<SearchHitResponse>>(client, "/api/v1/search?q=apples&limit=1"))!);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("201")]
    [InlineData("lots")]
    public async Task A_search_limit_out_of_range_is_400(string limit)
    {
        var user = await app.Database.AddUserAsync();

        var response = await app.CreateClientFor(user).GetAsync($"/api/v1/search?q=a&limit={limit}");

        await response.ErrorAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Tags_are_listed_and_find_their_notes_nested_ones_included()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var alpha = await client.CreateNoteAsync("Alpha", content: "#project/alpha");
        var general = await client.CreateNoteAsync("General", content: "#project and #Idea");

        var tags = await GetAsync<List<TagResponse>>(client, "/api/v1/tags");
        var project = await GetAsync<List<NoteSummaryResponse>>(client, "/api/v1/tags/project");
        var nested = await GetAsync<List<NoteSummaryResponse>>(client, "/api/v1/tags/project/alpha");
        var withHash = await GetAsync<List<NoteSummaryResponse>>(client, "/api/v1/tags/%23IDEA");
        var unused = await GetAsync<List<NoteSummaryResponse>>(client, "/api/v1/tags/nothing");

        // A tag counts the notes carrying it or any tag nested under it, so "project"
        // counts both notes.
        Assert.Equal([new TagResponse("idea", 1), new TagResponse("project", 2), new TagResponse("project/alpha", 1)], tags);
        Assert.Equal([alpha.Id, general.Id], project!.Select(n => n.Id));
        Assert.Equal([alpha.Id], nested!.Select(n => n.Id));
        Assert.Equal([general.Id], withHash!.Select(n => n.Id));
        Assert.Empty(unused!);
    }

    [Fact]
    public async Task The_graph_has_every_note_and_the_links_between_them()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var a = await client.CreateNoteAsync("A", content: "[[B]] and [[Nowhere]]");
        var b = await client.CreateNoteAsync("B", content: "[[A]]");
        var lonely = await client.CreateNoteAsync("Lonely");

        var graph = await GetAsync<GraphResponse>(client, "/api/v1/graph");

        Assert.Equal([a.Id, b.Id, lonely.Id], graph!.Nodes.Select(n => n.Id));
        Assert.Equal([new GraphEdgeResponse(a.Id, b.Id), new GraphEdgeResponse(b.Id, a.Id)], graph.Edges);
    }
}
