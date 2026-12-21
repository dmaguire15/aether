using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Aether.Api;
using Aether.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Aether.Tests;

// /api/v1/notes, through the real app's HTTP pipeline.
[Collection(AppCollection.Name)]
public sealed class NoteEndpointTests(AetherApp app)
{
    private static Task<HttpResponseMessage> SaveAsync(HttpClient client, int noteId, string content, string rowVersion) =>
        client.PutAsJsonAsync($"/api/v1/notes/{noteId}", new { content, rowVersion });

    private static async Task<NoteResponse> GetAsync(HttpClient client, int noteId) =>
        (await client.GetFromJsonAsync<NoteResponse>($"/api/v1/notes/{noteId}", ApiTestHelpers.Json))!;

    [Fact]
    public async Task A_note_is_created_with_its_text()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var folder = await client.CreateFolderAsync("Kitchen");

        var response = await client.PostAsJsonAsync("/api/v1/notes", new { title = "Soup", folderId = folder.Id, content = "Leeks #recipe" });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var note = await response.ReadAsync<NoteResponse>();
        Assert.Equal($"/api/v1/notes/{note.Id}", response.Headers.Location?.OriginalString);
        Assert.Equal((folder.Id, "Soup", "Leeks #recipe"), (note.FolderId, note.Title, note.Content));
        Assert.Equal(note, await GetAsync(client, note.Id));
        // The text was indexed like any save: its tag is listed.
        Assert.Contains(new TagResponse("recipe", 1), (await client.GetFromJsonAsync<List<TagResponse>>("/api/v1/tags", ApiTestHelpers.Json))!);
    }

    [Fact]
    public async Task Without_a_title_it_is_untitled()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);

        var first = await client.PostAsJsonAsync("/api/v1/notes", new { });
        var second = await client.PostAsJsonAsync("/api/v1/notes", new { });

        var untitled = await first.ReadAsync<NoteResponse>();
        Assert.Equal(("Untitled", ""), (untitled.Title, untitled.Content));
        Assert.Equal("Untitled 2", (await second.ReadAsync<NoteResponse>()).Title);
    }

    [Fact]
    public async Task The_json_uses_the_documented_names_and_utc_times()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var note = await client.CreateNoteAsync("Shape");

        var json = await client.GetStringAsync($"/api/v1/notes/{note.Id}");

        using var document = JsonDocument.Parse(json);
        Assert.Equal(
            ["id", "folderId", "title", "content", "rowVersion", "createdAt", "updatedAt"],
            document.RootElement.EnumerateObject().Select(p => p.Name));
        // UTC with a Z, to the second: what Swift's standard decoder reads.
        Assert.Matches("^\\d{4}-\\d\\d-\\d\\dT\\d\\d:\\d\\d:\\d\\dZ$", document.RootElement.GetProperty("updatedAt").GetString());
        // Base64 of SQL Server's 8-byte rowversion.
        Assert.Equal(8, Convert.FromBase64String(document.RootElement.GetProperty("rowVersion").GetString()!).Length);
    }

    [Fact]
    public async Task A_save_returns_the_new_row_version_for_the_next_save()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var note = await client.CreateNoteAsync("Diary");

        var first = await SaveAsync(client, note.Id, "Monday", note.RowVersion);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var saved = await first.ReadAsync<NoteSavedResponse>();
        Assert.Equal(note.Id, saved.Id);
        Assert.NotEqual(note.RowVersion, saved.RowVersion);

        var second = await SaveAsync(client, note.Id, "Monday, Tuesday", saved.RowVersion);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);

        var current = await GetAsync(client, note.Id);
        Assert.Equal("Monday, Tuesday", current.Content);
        Assert.Equal((await second.ReadAsync<NoteSavedResponse>()).RowVersion, current.RowVersion);
    }

    [Fact]
    public async Task A_save_from_an_old_version_is_409_with_the_note_as_it_is_now()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var note = await client.CreateNoteAsync("Shared", content: "start");

        // The PC saves first...
        var pc = await SaveAsync(client, note.Id, "the PC's text", note.RowVersion);
        var pcVersion = (await pc.ReadAsync<NoteSavedResponse>()).RowVersion;
        // ...then the phone saves from the version it loaded before that.
        var phone = await SaveAsync(client, note.Id, "the phone's text", note.RowVersion);

        Assert.Equal(HttpStatusCode.Conflict, phone.StatusCode);
        var conflict = await phone.ReadAsync<NoteConflictResponse>();
        Assert.False(string.IsNullOrWhiteSpace(conflict.Error));
        Assert.Equal((note.Id, "Shared", "the PC's text", pcVersion), (conflict.Current.Id, conflict.Current.Title, conflict.Current.Content, conflict.Current.RowVersion));
        Assert.Equal("the PC's text", (await GetAsync(client, note.Id)).Content);

        // "Keep mine": save again with the version from the conflict.
        var keepMine = await SaveAsync(client, note.Id, "the phone's text", conflict.Current.RowVersion);
        Assert.Equal(HttpStatusCode.OK, keepMine.StatusCode);
        Assert.Equal("the phone's text", (await GetAsync(client, note.Id)).Content);
    }

    [Fact]
    public async Task A_rename_elsewhere_also_gives_409_and_the_body_shows_the_text_is_unchanged()
    {
        // The row version changes on a rename too. The 409 carries the text, so
        // the app can see it is still the text it started from and save again.
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var note = await client.CreateNoteAsync("Before", content: "same text");
        await client.PatchAsJsonAsync($"/api/v1/notes/{note.Id}", new { title = "After" });

        var phone = await SaveAsync(client, note.Id, "edited on the phone", note.RowVersion);

        var conflict = await phone.ReadAsync<NoteConflictResponse>();
        Assert.Equal(HttpStatusCode.Conflict, phone.StatusCode);
        Assert.Equal(("After", "same text"), (conflict.Current.Title, conflict.Current.Content));
    }

    [Fact]
    public async Task Saving_text_the_note_already_has_is_not_a_conflict()
    {
        // The same save arriving twice (a retry after a dropped connection).
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var note = await client.CreateNoteAsync("Retry");
        var first = await (await SaveAsync(client, note.Id, "once", note.RowVersion)).ReadAsync<NoteSavedResponse>();

        var again = await SaveAsync(client, note.Id, "once", note.RowVersion);

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(first.RowVersion, (await again.ReadAsync<NoteSavedResponse>()).RowVersion);
    }

    [Fact]
    public async Task Text_over_the_limit_is_400_and_nothing_is_saved()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var note = await client.CreateNoteAsync("Long", content: "short");
        var tooLong = new string('a', NoteService.MaxContentLength + 1);

        var save = await SaveAsync(client, note.Id, tooLong, note.RowVersion);
        var create = await client.PostAsJsonAsync("/api/v1/notes", new { title = "Too long", content = tooLong });

        Assert.Equal("This note is too long to save.", await save.ErrorAsync(HttpStatusCode.BadRequest));
        Assert.Equal("This note is too long to save.", await create.ErrorAsync(HttpStatusCode.BadRequest));
        Assert.Equal("short", (await GetAsync(client, note.Id)).Content);
        Assert.Equal(["Long"], (await client.GetTreeAsync()).Notes.Select(n => n.Title));

        // Exactly at the limit is fine.
        var atLimit = await SaveAsync(client, note.Id, new string('a', NoteService.MaxContentLength), note.RowVersion);
        Assert.Equal(HttpStatusCode.OK, atLimit.StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not base64!")]
    [InlineData("AAAA")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAA==")]
    public async Task A_row_version_this_server_never_sent_is_400(string rowVersion)
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var note = await client.CreateNoteAsync("Versions", content: "kept");

        var response = await SaveAsync(client, note.Id, "x", rowVersion);

        Assert.Contains("rowVersion", await response.ErrorAsync(HttpStatusCode.BadRequest));
        Assert.Equal("kept", (await GetAsync(client, note.Id)).Content);
    }

    [Theory]
    [InlineData("{\"rowVersion\":\"AAAAAAAAB9E=\"}")]
    [InlineData("{\"content\":\"x\"}")]
    [InlineData("{\"content\":null,\"rowVersion\":\"AAAAAAAAB9E=\"}")]
    [InlineData("{\"content\":\"x\",\"rowVersion\":\"AAAAAAAAB9E=\"")]
    [InlineData("[]")]
    public async Task A_save_that_cant_be_read_is_400(string body)
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var note = await client.CreateNoteAsync("Bodies", content: "kept");

        var response = await client.SendRawAsync(HttpMethod.Put, $"/api/v1/notes/{note.Id}", body);

        await response.ErrorAsync(HttpStatusCode.BadRequest);
        Assert.Equal("kept", (await GetAsync(client, note.Id)).Content);
    }

    [Fact]
    public async Task A_trashed_or_unknown_note_is_404_everywhere()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var note = await client.CreateNoteAsync("Gone");
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/notes/{note.Id}")).StatusCode);

        foreach (var id in new[] { note.Id, 999_999 })
        {
            Assert.Equal("That note doesn't exist.", await (await client.GetAsync($"/api/v1/notes/{id}")).ErrorAsync(HttpStatusCode.NotFound));
            await (await SaveAsync(client, id, "x", note.RowVersion)).ErrorAsync(HttpStatusCode.NotFound);
            await (await client.PatchAsJsonAsync($"/api/v1/notes/{id}", new { title = "X" })).ErrorAsync(HttpStatusCode.NotFound);
            await (await client.DeleteAsync($"/api/v1/notes/{id}")).ErrorAsync(HttpStatusCode.NotFound);
            await (await client.GetAsync($"/api/v1/notes/{id}/backlinks")).ErrorAsync(HttpStatusCode.NotFound);
        }
    }

    [Fact]
    public async Task Patch_renames_and_moves()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var folder = await client.CreateFolderAsync("Work");
        var note = await client.CreateNoteAsync("Draft");

        var renamed = await client.PatchAsJsonAsync($"/api/v1/notes/{note.Id}", new { title = "Plan" });
        Assert.Equal(new NoteSummaryResponse(note.Id, null, "Plan"), await renamed.ReadAsync<NoteSummaryResponse>());

        var moved = await client.PatchAsJsonAsync($"/api/v1/notes/{note.Id}", new { move = new { folderId = folder.Id } });
        Assert.Equal(new NoteSummaryResponse(note.Id, folder.Id, "Plan"), await moved.ReadAsync<NoteSummaryResponse>());

        var both = await client.PatchAsJsonAsync($"/api/v1/notes/{note.Id}", new { title = "Final", move = new { } });
        Assert.Equal(new NoteSummaryResponse(note.Id, null, "Final"), await both.ReadAsync<NoteSummaryResponse>());
    }

    [Fact]
    public async Task A_refused_patch_changes_nothing()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        await client.CreateNoteAsync("Clash");
        var note = await client.CreateNoteAsync("Original");

        // The rename is fine, the move isn't (no such folder): the rename is undone.
        var response = await client.PatchAsJsonAsync($"/api/v1/notes/{note.Id}", new { title = "Clash 2", move = new { folderId = 999_999 } });
        Assert.Equal("That folder doesn't exist any more.", await response.ErrorAsync(HttpStatusCode.BadRequest));

        var taken = await client.PatchAsJsonAsync($"/api/v1/notes/{note.Id}", new { title = "Clash" });
        Assert.Equal("There is already a note named “Clash” here.", await taken.ErrorAsync(HttpStatusCode.BadRequest));

        Assert.Equal(new NoteSummaryResponse(note.Id, null, "Original"), (await client.GetTreeAsync()).Notes.Single(n => n.Id == note.Id));
    }

    [Fact]
    public async Task Backlinks_list_the_notes_linking_here()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var target = await client.CreateNoteAsync("Target");
        var source = await client.CreateNoteAsync("Source", content: "See [[Target]].");
        await client.CreateNoteAsync("Unrelated", content: "Nothing here.");

        var response = await client.GetFromJsonAsync<List<NoteSummaryResponse>>($"/api/v1/notes/{target.Id}/backlinks", ApiTestHelpers.Json);

        Assert.Equal([new NoteSummaryResponse(source.Id, null, "Source")], response);
    }

    [Fact]
    public async Task Successful_changes_tell_open_tabs_and_refused_ones_dont()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        using var events = new VaultEventRecorder(app);

        var note = await client.CreateNoteAsync("Events");
        var saved = await (await SaveAsync(client, note.Id, "one", note.RowVersion)).ReadAsync<NoteSavedResponse>();
        await client.PatchAsJsonAsync($"/api/v1/notes/{note.Id}", new { title = "Renamed" });
        Assert.Equal(3, events.CountFor(user));

        // Refused or not a change: a conflict, an identical retry, too long, a
        // bad version, unknown notes, a missing token, reads.
        await SaveAsync(client, note.Id, "stale", note.RowVersion);
        await SaveAsync(client, note.Id, new string('a', NoteService.MaxContentLength + 1), saved.RowVersion);
        await SaveAsync(client, note.Id, "x", "bad");
        await SaveAsync(client, 999_999, "x", saved.RowVersion);
        await client.PatchAsJsonAsync("/api/v1/notes/999999", new { title = "X" });
        await client.DeleteAsync("/api/v1/notes/999999");
        await client.PostAsJsonAsync("/api/v1/notes", new { title = "Renamed" });
        await app.CreateClientFor(user, withAntiforgery: false).PostAsJsonAsync("/api/v1/notes", new { title = "Forged" });
        await GetAsync(client, note.Id);
        await client.GetAsync($"/api/v1/notes/{note.Id}/backlinks");
        Assert.Equal(3, events.CountFor(user));

        await client.DeleteAsync($"/api/v1/notes/{note.Id}");
        Assert.Equal(4, events.CountFor(user));
    }

    [Fact]
    public async Task A_save_through_the_api_reaches_what_the_website_reads()
    {
        // Same services, same rules: what the API saved is what NoteService sees.
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var note = await client.CreateNoteAsync("Both");
        await SaveAsync(client, note.Id, "from the API", note.RowVersion);

        var seen = await app.WithServicesAsync(s => s.GetRequiredService<NoteService>().GetNoteAsync(user, note.Id));

        Assert.Equal("from the API", seen!.Content);
    }
}
