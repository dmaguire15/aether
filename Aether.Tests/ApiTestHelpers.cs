using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Aether.Api;
using Aether.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Aether.Tests;

// Small helpers shared by the /api/v1 endpoint tests.
public static class ApiTestHelpers
{
    // How the API writes JSON: camelCase, enums as camelCase words.
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static async Task<T> ReadAsync<T>(this HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<T>(Json))!;

    // Checks the status, and that the body is the standard { "error": "..." }.
    // Returns the message.
    public static async Task<string> ErrorAsync(this HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected}, got {(int)response.StatusCode}: {body}");
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(body);
        var error = json.RootElement.GetProperty("error").GetString();
        Assert.False(string.IsNullOrWhiteSpace(error));
        return error!;
    }

    public static Task<HttpResponseMessage> PatchAsJsonAsync<T>(this HttpClient client, string url, T body) =>
        client.SendAsync(new HttpRequestMessage(HttpMethod.Patch, url) { Content = JsonContent.Create(body, options: Json) });

    // A request with a raw body, for the tests about bodies the API can't read.
    public static Task<HttpResponseMessage> SendRawAsync(
        this HttpClient client, HttpMethod method, string url, string body, string contentType = "application/json") =>
        client.SendAsync(new HttpRequestMessage(method, url) { Content = new StringContent(body, Encoding.UTF8, contentType) });

    public static async Task<FolderResponse> CreateFolderAsync(this HttpClient client, string? name = null, int? parentId = null)
    {
        var response = await client.PostAsJsonAsync("/api/v1/folders", new CreateFolderRequest(name, parentId), Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.ReadAsync<FolderResponse>();
    }

    public static async Task<NoteResponse> CreateNoteAsync(
        this HttpClient client, string? title = null, int? folderId = null, string? content = null)
    {
        var response = await client.PostAsJsonAsync("/api/v1/notes", new CreateNoteRequest(title, folderId, content), Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.ReadAsync<NoteResponse>();
    }

    public static async Task<Aether.Models.FileSummary> UploadAsync(
        this HttpClient client, string name, byte[] bytes, int? folderId = null)
    {
        var form = new MultipartFormDataContent { { new ByteArrayContent(bytes), "file", name } };
        if (folderId is not null)
            form.Add(new StringContent(folderId.ToString()!), "folderId");
        var response = await client.PostAsync("/api/v1/files", form);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return Assert.Single((await response.ReadAsync<UploadResponse>()).Created);
    }

    public static Task<TreeResponse> GetTreeAsync(this HttpClient client) =>
        client.GetFromJsonAsync<TreeResponse>("/api/v1/tree", Json)!;
}

// Counts VaultEvents.NotifyChanged calls per user while it is alive, so a test
// can check that a change through the API tells the open tabs (and that a
// refused one doesn't). Each test uses fresh users, so counting by user keeps
// tests from seeing each other's events.
public sealed class VaultEventRecorder : IDisposable
{
    private readonly VaultEvents events;
    private readonly ConcurrentQueue<(int UserId, object? Source)> seen = new();

    public VaultEventRecorder(AetherApp app)
    {
        events = app.Services.GetRequiredService<VaultEvents>();
        events.Changed += OnChanged;
    }

    public int CountFor(int userId) => seen.Count(e => e.UserId == userId);

    // Every event so far came with no source: the API isn't a tab.
    public bool AllWithoutSource => seen.All(e => e.Source is null);

    private void OnChanged(int userId, object? source) => seen.Enqueue((userId, source));

    public void Dispose() => events.Changed -= OnChanged;
}
