using System.Net;
using System.Net.Http.Json;
using Aether.Api;
using Aether.Models;
using Aether.Services;

namespace Aether.Tests;

// Renaming, moving and trashing files (PATCH and DELETE /api/v1/files/{id}),
// and the upload's part in the API-wide rules. Uploading and downloading
// themselves are in FileEndpointTests.
[Collection(AppCollection.Name)]
public sealed class FileChangeEndpointTests(AetherApp app)
{
    private static byte[] SomeBytes(int count)
    {
        var bytes = new byte[count];
        new Random(count).NextBytes(bytes);
        return bytes;
    }

    [Fact]
    public async Task Patch_renames_and_moves_a_file()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var folder = await client.CreateFolderAsync("Receipts");
        var file = await client.UploadAsync("scan.pdf", [1, 2, 3]);

        var renamed = await client.PatchAsJsonAsync($"/api/v1/files/{file.Id}", new { name = "Receipt 2026.pdf" });
        Assert.Equal(file with { Name = "Receipt 2026.pdf" }, await renamed.ReadAsync<FileSummary>());

        var moved = await client.PatchAsJsonAsync($"/api/v1/files/{file.Id}", new { move = new { folderId = folder.Id } });
        Assert.Equal(file with { Name = "Receipt 2026.pdf", FolderId = folder.Id }, await moved.ReadAsync<FileSummary>());

        // Renaming to another extension changes only the name, never how it's served.
        var both = await client.PatchAsJsonAsync($"/api/v1/files/{file.Id}", new { name = "receipt.txt", move = new { } });
        Assert.Equal(file with { Name = "receipt.txt", FolderId = null }, await both.ReadAsync<FileSummary>());
        var download = await client.GetAsync($"/api/v1/files/{file.Id}");
        Assert.Equal("application/pdf", download.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task A_refused_patch_is_400_with_the_message_and_changes_nothing()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        await client.UploadAsync("taken.png", [1]);
        var file = await client.UploadAsync("photo.png", [2]);

        Assert.Equal("There is already a file named “taken.png” here.",
            await (await client.PatchAsJsonAsync($"/api/v1/files/{file.Id}", new { name = "taken.png" })).ErrorAsync(HttpStatusCode.BadRequest));
        Assert.Equal("That folder doesn't exist any more.",
            await (await client.PatchAsJsonAsync($"/api/v1/files/{file.Id}", new { name = "new.png", move = new { folderId = 999_999 } })).ErrorAsync(HttpStatusCode.BadRequest));
        await (await client.PatchAsJsonAsync($"/api/v1/files/{file.Id}", new { })).ErrorAsync(HttpStatusCode.BadRequest);

        Assert.Equal(file, (await client.GetTreeAsync()).Files.Single(f => f.Id == file.Id));
    }

    [Fact]
    public async Task Delete_trashes_the_file()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var file = await client.UploadAsync("old.png", [1, 2]);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/files/{file.Id}")).StatusCode);

        Assert.Empty((await client.GetTreeAsync()).Files);
        await (await client.GetAsync($"/api/v1/files/{file.Id}")).ErrorAsync(HttpStatusCode.NotFound);
        await (await client.DeleteAsync($"/api/v1/files/{file.Id}")).ErrorAsync(HttpStatusCode.NotFound);
        await (await client.PatchAsJsonAsync($"/api/v1/files/{file.Id}", new { name = "x.png" })).ErrorAsync(HttpStatusCode.NotFound);
        // Still counted against the quota until it is purged.
        Assert.Equal(2, (await client.GetFromJsonAsync<StorageUsage>("/api/v1/files/usage"))!.UsedBytes);
    }

    [Fact]
    public async Task Changes_and_uploads_tell_open_tabs_and_refused_ones_dont()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        using var events = new VaultEventRecorder(app);

        var file = await client.UploadAsync("a.png", [1]);
        Assert.Equal(1, events.CountFor(user));
        await client.PatchAsJsonAsync($"/api/v1/files/{file.Id}", new { name = "b.png" });
        await client.DeleteAsync($"/api/v1/files/{file.Id}");
        Assert.Equal(3, events.CountFor(user));

        // An upload where every file is refused, an unknown file, a missing
        // token, reads.
        await client.PostAsync("/api/v1/files", new MultipartFormDataContent { { new ByteArrayContent([]), "file", "empty.txt" } });
        await client.PatchAsJsonAsync($"/api/v1/files/{Guid.NewGuid()}", new { name = "x.png" });
        await client.DeleteAsync($"/api/v1/files/{Guid.NewGuid()}");
        await app.CreateClientFor(user, withAntiforgery: false).PostAsync("/api/v1/files",
            new MultipartFormDataContent { { new ByteArrayContent([1]), "file", "forged.txt" } });
        await client.GetAsync("/api/v1/files");
        await client.GetAsync("/api/v1/files/usage");
        Assert.Equal(3, events.CountFor(user));
    }

    [Fact]
    public async Task An_upload_bigger_than_the_json_limit_still_goes_through()
    {
        // The /api/v1 group caps request bodies for JSON; uploads have a limit
        // of their own, which must win. Five files at the test's 1 MB file
        // limit is more than the JSON cap.
        Assert.True(5 * AetherApp.MaxFileBytes > ApiEndpoints.MaxJsonRequestBytes);
        var user = await app.Database.AddUserAsync();
        var form = new MultipartFormDataContent();
        for (var i = 1; i <= 5; i++)
            form.Add(new ByteArrayContent(SomeBytes((int)AetherApp.MaxFileBytes)), "file", $"big {i}.bin");

        var response = await app.CreateClientFor(user).PostAsync("/api/v1/files", form);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(5, (await response.ReadAsync<UploadResponse>()).Created.Count);
    }
}
