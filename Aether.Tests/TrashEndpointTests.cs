using System.Net;
using System.Net.Http.Json;
using Aether.Api;
using Aether.Services;

namespace Aether.Tests;

// /api/v1/trash: listing and restoring.
[Collection(AppCollection.Name)]
public sealed class TrashEndpointTests(AetherApp app)
{
    private static Task<List<TrashItemResponse>?> ListAsync(HttpClient client) =>
        client.GetFromJsonAsync<List<TrashItemResponse>>("/api/v1/trash", ApiTestHelpers.Json);

    [Fact]
    public async Task The_trash_lists_what_was_trashed_with_the_right_ids()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var folder = await client.CreateFolderAsync("Old folder");
        await client.CreateNoteAsync("Inside", folder.Id);
        var note = await client.CreateNoteAsync("Old note");
        var file = await client.UploadAsync("old.png", [1]);
        await client.DeleteAsync($"/api/v1/folders/{folder.Id}");
        await client.DeleteAsync($"/api/v1/notes/{note.Id}");
        await client.DeleteAsync($"/api/v1/files/{file.Id}");

        var items = await ListAsync(client);
        var json = await client.GetStringAsync("/api/v1/trash");

        // The note inside the folder is represented by the folder.
        Assert.Equal(3, items!.Count);
        Assert.Contains(items, i => i is { Kind: TrashKind.Folder, FileId: null, Name: "Old folder" } && i.Id == folder.Id);
        Assert.Contains(items, i => i is { Kind: TrashKind.Note, FileId: null, Name: "Old note" } && i.Id == note.Id);
        Assert.Contains(items, i => i is { Kind: TrashKind.File, Id: null, Name: "old.png" } && i.FileId == file.Id);
        Assert.Contains("\"kind\":\"folder\"", json);
        Assert.Matches("\"deletedAt\":\"\\d{4}-\\d\\d-\\d\\dT\\d\\d:\\d\\d:\\d\\dZ\"", json);
    }

    [Fact]
    public async Task Each_kind_can_be_restored()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var folder = await client.CreateFolderAsync("Folder");
        var inside = await client.CreateNoteAsync("Inside", folder.Id);
        var note = await client.CreateNoteAsync("Note");
        var file = await client.UploadAsync("file.png", [1]);
        await client.DeleteAsync($"/api/v1/folders/{folder.Id}");
        await client.DeleteAsync($"/api/v1/notes/{note.Id}");
        await client.DeleteAsync($"/api/v1/files/{file.Id}");

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/v1/trash/restore", new { kind = "folder", id = folder.Id })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/v1/trash/restore", new { kind = "note", id = note.Id })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/v1/trash/restore", new { kind = "file", fileId = file.Id })).StatusCode);

        var tree = await client.GetTreeAsync();
        Assert.Equal([folder.Id], tree.Folders.Select(f => f.Id));
        Assert.Equal([inside.Id, note.Id], tree.Notes.Select(n => n.Id));
        Assert.Equal([file.Id], tree.Files.Select(f => f.Id));
        Assert.Empty((await ListAsync(client))!);
    }

    [Fact]
    public async Task Restoring_what_isnt_in_the_trash_is_404()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var live = await client.CreateNoteAsync("Live");

        await (await client.PostAsJsonAsync("/api/v1/trash/restore", new { kind = "note", id = live.Id })).ErrorAsync(HttpStatusCode.NotFound);
        await (await client.PostAsJsonAsync("/api/v1/trash/restore", new { kind = "folder", id = 999_999 })).ErrorAsync(HttpStatusCode.NotFound);
        await (await client.PostAsJsonAsync("/api/v1/trash/restore", new { kind = "file", fileId = Guid.NewGuid() })).ErrorAsync(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("{\"kind\":\"note\"}")]
    [InlineData("{\"kind\":\"file\",\"id\":3}")]
    [InlineData("{\"kind\":\"folder\",\"fileId\":\"0f8fad5b-d9cb-469f-a165-70867728950e\"}")]
    [InlineData("{\"kind\":\"spoon\",\"id\":3}")]
    [InlineData("{\"kind\":1,\"id\":3}")]
    [InlineData("{\"id\":3}")]
    public async Task A_restore_request_that_doesnt_make_sense_is_400(string body)
    {
        var user = await app.Database.AddUserAsync();

        var response = await app.CreateClientFor(user).SendRawAsync(HttpMethod.Post, "/api/v1/trash/restore", body);

        await response.ErrorAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_restore_tells_open_tabs()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var note = await client.CreateNoteAsync("Note");
        await client.DeleteAsync($"/api/v1/notes/{note.Id}");
        using var events = new VaultEventRecorder(app);

        await client.PostAsJsonAsync("/api/v1/trash/restore", new { kind = "note", id = 999_999 });
        await client.GetAsync("/api/v1/trash");
        Assert.Equal(0, events.CountFor(user));

        await client.PostAsJsonAsync("/api/v1/trash/restore", new { kind = "note", id = note.Id });
        Assert.Equal(1, events.CountFor(user));
    }
}
