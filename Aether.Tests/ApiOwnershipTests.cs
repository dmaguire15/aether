using System.Net;
using System.Net.Http.Json;
using Aether.Api;
using Aether.Models;
using Aether.Services;

namespace Aether.Tests;

// One user can never read or change another's folders, notes or files through
// any /api/v1 endpoint. Someone else's item answers exactly as an item that
// doesn't exist: 404 with the same body (never 403, never any of its data),
// or, where it is named as a destination, the same 400 as a missing folder.
[Collection(AppCollection.Name)]
public sealed class ApiOwnershipTests(AetherApp app)
{
    private sealed record AlicesVault(
        TestAccount Alice, FolderResponse Folder, NoteResponse Note, FileSummary File,
        NoteResponse TrashedNote, FolderResponse TrashedFolder, FileSummary TrashedFile);

    private async Task<AlicesVault> CreateAlicesVaultAsync()
    {
        var alice = await app.CreateAccountAsync();
        var client = app.CreateClientFor(alice.Id);
        var folder = await client.CreateFolderAsync("Private");
        var note = await client.CreateNoteAsync("Diary", folder.Id, "secret words #private [[Other]]");
        await client.CreateNoteAsync("Other", content: "links to [[Diary]]");
        var file = await client.UploadAsync("passport.jpg", [1, 2, 3], folder.Id);
        var trashedNote = await client.CreateNoteAsync("Binned note");
        var trashedFolder = await client.CreateFolderAsync("Binned folder");
        var trashedFile = await client.UploadAsync("binned.png", [4]);
        await client.DeleteAsync($"/api/v1/notes/{trashedNote.Id}");
        await client.DeleteAsync($"/api/v1/folders/{trashedFolder.Id}");
        await client.DeleteAsync($"/api/v1/files/{trashedFile.Id}");
        return new AlicesVault(alice, folder, note, file, trashedNote, trashedFolder, trashedFile);
    }

    // Bob, signed in by the test scheme (with an anti-forgery token, as the
    // website would be) or by a real bearer token (as the phone app would be).
    private async Task<(int Bob, HttpClient Client)> BobAsync(bool withBearerToken)
    {
        var bob = await app.CreateAccountAsync();
        return withBearerToken
            ? (bob.Id, app.CreateApiClient(bearerToken: (await app.SignInAsync(bob)).AccessToken))
            : (bob.Id, app.CreateClientFor(bob.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Someone_elses_items_are_not_found(bool withBearerToken)
    {
        var vault = await CreateAlicesVaultAsync();
        var (_, bob) = await BobAsync(withBearerToken);
        var (folder, note, file) = (vault.Folder.Id, vault.Note.Id, vault.File.Id);

        var attempts = new List<HttpResponseMessage>
        {
            await bob.PatchAsJsonAsync($"/api/v1/folders/{folder}", new { name = "Mine now" }),
            await bob.DeleteAsync($"/api/v1/folders/{folder}"),
            await bob.GetAsync($"/api/v1/notes/{note}"),
            await bob.PutAsJsonAsync($"/api/v1/notes/{note}", new { content = "overwritten", rowVersion = vault.Note.RowVersion }),
            await bob.PatchAsJsonAsync($"/api/v1/notes/{note}", new { title = "Mine now" }),
            await bob.DeleteAsync($"/api/v1/notes/{note}"),
            await bob.GetAsync($"/api/v1/notes/{note}/backlinks"),
            await bob.GetAsync($"/api/v1/files/{file}"),
            await bob.PatchAsJsonAsync($"/api/v1/files/{file}", new { name = "mine.jpg" }),
            await bob.DeleteAsync($"/api/v1/files/{file}"),
            await bob.PostAsJsonAsync("/api/v1/trash/restore", new { kind = "note", id = vault.TrashedNote.Id }),
            await bob.PostAsJsonAsync("/api/v1/trash/restore", new { kind = "folder", id = vault.TrashedFolder.Id }),
            await bob.PostAsJsonAsync("/api/v1/trash/restore", new { kind = "file", fileId = vault.TrashedFile.Id }),
        };
        foreach (var response in attempts)
        {
            var body = await response.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.DoesNotContain("secret", body);
            Assert.DoesNotContain("Diary", body);
            Assert.DoesNotContain("passport", body);
        }

        // Word for word what an id that never existed gets.
        Assert.Equal(
            await (await bob.GetAsync("/api/v1/notes/999999")).Content.ReadAsStringAsync(),
            await (await bob.GetAsync($"/api/v1/notes/{note}")).Content.ReadAsStringAsync());
        Assert.Equal(
            await (await bob.DeleteAsync("/api/v1/folders/999999")).Content.ReadAsStringAsync(),
            await (await bob.DeleteAsync($"/api/v1/folders/{folder}")).Content.ReadAsStringAsync());
        Assert.Equal(
            await (await bob.GetAsync($"/api/v1/files/{Guid.NewGuid()}")).Content.ReadAsStringAsync(),
            await (await bob.GetAsync($"/api/v1/files/{file}")).Content.ReadAsStringAsync());

        await AssertAlicesVaultUntouchedAsync(vault);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Someone_elses_folder_cant_be_used_as_a_destination(bool withBearerToken)
    {
        var vault = await CreateAlicesVaultAsync();
        var (_, bob) = await BobAsync(withBearerToken);
        var bobsNote = await bob.CreateNoteAsync("Bob's");
        var bobsFolder = await bob.CreateFolderAsync("Bob's");
        var bobsFile = await bob.UploadAsync("bob.png", [9]);
        const string missing = "That folder doesn't exist any more.";

        Assert.Equal(missing, await (await bob.PostAsJsonAsync("/api/v1/folders", new { name = "In", parentId = vault.Folder.Id })).ErrorAsync(HttpStatusCode.BadRequest));
        Assert.Equal(missing, await (await bob.PostAsJsonAsync("/api/v1/notes", new { title = "In", folderId = vault.Folder.Id })).ErrorAsync(HttpStatusCode.BadRequest));
        Assert.Equal(missing, await (await bob.PatchAsJsonAsync($"/api/v1/notes/{bobsNote.Id}", new { move = new { folderId = vault.Folder.Id } })).ErrorAsync(HttpStatusCode.BadRequest));
        Assert.Equal(missing, await (await bob.PatchAsJsonAsync($"/api/v1/folders/{bobsFolder.Id}", new { move = new { folderId = vault.Folder.Id } })).ErrorAsync(HttpStatusCode.BadRequest));
        Assert.Equal(missing, await (await bob.PatchAsJsonAsync($"/api/v1/files/{bobsFile.Id}", new { move = new { folderId = vault.Folder.Id } })).ErrorAsync(HttpStatusCode.BadRequest));

        await AssertAlicesVaultUntouchedAsync(vault);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_vault_wide_views_show_only_your_own(bool withBearerToken)
    {
        var vault = await CreateAlicesVaultAsync();
        var (bobId, bob) = await BobAsync(withBearerToken);

        var tree = await bob.GetTreeAsync();
        Assert.Empty(tree.Folders);
        Assert.Empty(tree.Notes);
        Assert.Empty(tree.Files);
        Assert.Equal("[]", await bob.GetStringAsync("/api/v1/search?q=secret"));
        Assert.Equal("[]", await bob.GetStringAsync("/api/v1/tags"));
        Assert.Equal("[]", await bob.GetStringAsync("/api/v1/tags/private"));
        Assert.Equal("{\"nodes\":[],\"edges\":[]}", await bob.GetStringAsync("/api/v1/graph"));
        Assert.Equal("[]", await bob.GetStringAsync("/api/v1/trash"));
        Assert.Equal("[]", await bob.GetStringAsync("/api/v1/files"));
        Assert.Equal(0, (await bob.GetFromJsonAsync<StorageUsage>("/api/v1/files/usage"))!.UsedBytes);
        Assert.Equal(bobId, (await bob.GetFromJsonAsync<MeResponse>("/api/v1/me", ApiTestHelpers.Json))!.Id);

        await AssertAlicesVaultUntouchedAsync(vault);
    }

    private async Task AssertAlicesVaultUntouchedAsync(AlicesVault vault)
    {
        var alice = app.CreateClientFor(vault.Alice.Id);
        var tree = await alice.GetTreeAsync();
        Assert.Equal([vault.Folder], tree.Folders);
        Assert.Equal(["Diary", "Other"], tree.Notes.Select(n => n.Title));
        Assert.Equal([vault.File], tree.Files);
        Assert.Equal(vault.Note, await alice.GetFromJsonAsync<NoteResponse>($"/api/v1/notes/{vault.Note.Id}", ApiTestHelpers.Json));
        Assert.Equal(3, (await alice.GetFromJsonAsync<List<TrashItemResponse>>("/api/v1/trash", ApiTestHelpers.Json))!.Count);
    }
}
