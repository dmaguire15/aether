using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Aether.Api;
using Aether.Models;
using Aether.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Aether.Tests;

// The /api/v1/files endpoints, through the real app's HTTP pipeline.
[Collection(AppCollection.Name)]
public sealed class FileEndpointTests(AetherApp app)
{
    private static byte[] SomeBytes(int count)
    {
        var bytes = new byte[count];
        new Random(count).NextBytes(bytes);
        return bytes;
    }

    // A form like a browser sends: the file name as raw UTF-8 in the part's
    // Content-Disposition, and a Content-Type the browser guessed.
    private static MultipartFormDataContent Form(int? folderId, params (string Name, byte[] Bytes)[] files)
    {
        var form = new MultipartFormDataContent { HeaderEncodingSelector = (_, _) => Encoding.UTF8 };
        foreach (var (name, bytes) in files)
        {
            var part = new ByteArrayContent(bytes);
            part.Headers.TryAddWithoutValidation("Content-Disposition", $"form-data; name=\"file\"; filename=\"{name}\"");
            part.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            form.Add(part);
        }
        if (folderId is not null)
            form.Add(new StringContent(folderId.ToString()!), "folderId");
        return form;
    }

    private async Task<FileSummary> UploadAsync(HttpClient client, string name, byte[] bytes, int? folderId = null)
    {
        var response = await client.PostAsync("/api/v1/files", Form(folderId, (name, bytes)));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<UploadResponse>();
        return Assert.Single(body!.Created);
    }

    private Task<T> WithFilesAsync<T>(Func<FileService, Task<T>> action) =>
        app.WithServicesAsync(services => action(services.GetRequiredService<FileService>()));

    // What the app's storage folder holds for the user, temporary files included.
    private string[] StoredFilesOf(int userId)
    {
        var folder = Path.Combine(app.StorageRoot, userId.ToString());
        return Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
    }

    [Theory]
    [InlineData("GET", "/api/v1/files")]
    [InlineData("GET", "/api/v1/files/usage")]
    [InlineData("GET", "/api/v1/files/0f8fad5b-d9cb-469f-a165-70867728950e")]
    [InlineData("POST", "/api/v1/files")]
    public async Task Without_signing_in_the_answer_is_401_not_a_redirect(string method, string url)
    {
        var client = app.CreateClientFor(null);
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method == "POST")
            request.Content = Form(null, ("a.txt", [1]));

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task An_uploaded_file_downloads_with_the_same_bytes()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var bytes = SomeBytes(300_000);

        var response = await client.PostAsync("/api/v1/files", Form(null, ("scan.pdf", bytes)));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<UploadResponse>();
        var file = Assert.Single(body!.Created);
        Assert.Empty(body.Failed);
        Assert.Null(body.Error);
        Assert.Equal((null, "scan.pdf", "application/pdf", 300_000L), (file.FolderId, file.Name, file.MimeType, file.SizeBytes));

        var download = await client.GetAsync($"/api/v1/files/{file.Id}");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("application/pdf", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal(bytes, await download.Content.ReadAsByteArrayAsync());

        // Stored in the app's configured folder, under the user's id.
        Assert.Single(StoredFilesOf(user));
    }

    [Fact]
    public async Task The_json_uses_the_documented_names()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);

        var response = await client.PostAsync("/api/v1/files", Form(null, ("a.txt", [1, 2])));
        var json = await response.Content.ReadAsStringAsync();

        Assert.Matches("^\\{\"created\":\\[\\{\"id\":\"[0-9a-f-]{36}\",\"folderId\":null,\"name\":\"a.txt\",\"mimeType\":\"text/plain\",\"sizeBytes\":2\\}\\],\"failed\":\\[\\]\\}$", json);
    }

    [Fact]
    public async Task An_upload_without_the_antiforgery_token_is_refused()
    {
        var user = await app.Database.AddUserAsync();
        var withoutToken = app.CreateClientFor(user, withAntiforgery: false);

        var response = await withoutToken.PostAsync("/api/v1/files", Form(null, ("a.txt", [1])));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await WithFilesAsync(files => files.GetSummariesAsync(user)));

        // Another user's token doesn't do either.
        var other = await app.Database.AddUserAsync();
        var borrowed = app.CreateClientFor(other);
        borrowed.DefaultRequestHeaders.Remove(TestAuthHandler.UserHeader);
        borrowed.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, user.ToString());
        Assert.Equal(HttpStatusCode.BadRequest, (await borrowed.PostAsync("/api/v1/files", Form(null, ("a.txt", [1])))).StatusCode);

        var withToken = app.CreateClientFor(user);
        Assert.Equal(HttpStatusCode.Created, (await withToken.PostAsync("/api/v1/files", Form(null, ("a.txt", [1])))).StatusCode);
    }

    [Fact]
    public async Task Another_users_file_is_not_found()
    {
        var alice = await app.Database.AddUserAsync();
        var bob = await app.Database.AddUserAsync();
        var file = await UploadAsync(app.CreateClientFor(alice), "passport.jpg", [1, 2, 3]);
        var bobsClient = app.CreateClientFor(bob);

        Assert.Equal(HttpStatusCode.NotFound, (await bobsClient.GetAsync($"/api/v1/files/{file.Id}")).StatusCode);
        Assert.Empty(await bobsClient.GetFromJsonAsync<List<FileSummary>>("/api/v1/files") ?? []);
        Assert.Equal(0, (await bobsClient.GetFromJsonAsync<StorageUsage>("/api/v1/files/usage"))?.UsedBytes);
    }

    [Fact]
    public async Task A_trashed_or_unknown_file_is_not_found()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var file = await UploadAsync(client, "old.png", [1, 2, 3]);
        await WithFilesAsync(files => files.TrashAsync(user, file.Id));

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/files/{file.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/files/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/files/not-a-guid")).StatusCode);
    }

    [Fact]
    public async Task The_list_and_usage_show_the_users_own_files()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        await UploadAsync(client, "b.png", [1, 2, 3]);
        await UploadAsync(client, "a.png", [1, 2]);

        var list = await client.GetFromJsonAsync<List<FileSummary>>("/api/v1/files");
        var usage = await client.GetFromJsonAsync<StorageUsage>("/api/v1/files/usage");

        Assert.Equal(["a.png", "b.png"], list!.Select(f => f.Name));
        Assert.Equal(new StorageUsage(5, 1024L * 1024 * 1024, AetherApp.MaxFileBytes), usage);
    }

    [Theory]
    [InlineData("drawing.svg", "image/svg+xml")]
    [InlineData("page.html", "text/html")]
    [InlineData("page.xhtml", "application/xhtml+xml")]
    [InlineData("data.xml", "text/xml")]
    [InlineData("script.js", "text/javascript")]
    [InlineData("unknown.thing", "application/octet-stream")]
    public async Task Types_that_could_run_script_always_download(string name, string mimeType)
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        // The browser said image/png (see Form); the server decides from the name.
        var file = await UploadAsync(client, name, Encoding.UTF8.GetBytes("<script>alert(1)</script>"));

        var response = await client.GetAsync($"/api/v1/files/{file.Id}");

        Assert.Equal(mimeType, file.MimeType);
        Assert.Equal(mimeType, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Contains("sandbox", response.Headers.GetValues("Content-Security-Policy").Single());
    }

    [Theory]
    [InlineData("photo.png")]
    [InlineData("photo.jpg")]
    [InlineData("doc.pdf")]
    [InlineData("notes.txt")]
    [InlineData("clip.mp4")]
    public async Task Safe_types_show_in_the_tab_unless_a_download_is_asked_for(string name)
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var file = await UploadAsync(client, name, [1, 2, 3]);

        var shown = await client.GetAsync($"/api/v1/files/{file.Id}");
        var downloaded = await client.GetAsync($"/api/v1/files/{file.Id}?download=1");

        Assert.Equal("inline", shown.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("attachment", downloaded.Content.Headers.ContentDisposition?.DispositionType);
    }

    [Fact]
    public async Task Every_file_comes_with_the_security_headers()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var png = await UploadAsync(client, "photo.png", [1, 2, 3]);
        var pdf = await UploadAsync(client, "doc.pdf", [1, 2, 3]);

        var image = await client.GetAsync($"/api/v1/files/{png.Id}");
        var document = await client.GetAsync($"/api/v1/files/{pdf.Id}");

        foreach (var response in new[] { image, document })
        {
            Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.True(response.Headers.CacheControl is { Private: true, NoCache: true, Public: false });
            Assert.Equal("same-origin", response.Headers.GetValues("Cross-Origin-Resource-Policy").Single());
            Assert.Contains("default-src 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
        }
        Assert.Equal(
            "sandbox; default-src 'none'; style-src 'unsafe-inline'; img-src 'self' data:; media-src 'self'",
            image.Headers.GetValues("Content-Security-Policy").Single());
        // PDFs without sandbox, which stops Chrome's PDF viewer.
        Assert.Equal(
            "default-src 'none'; style-src 'unsafe-inline'; img-src 'self' data:; object-src 'self'",
            document.Headers.GetValues("Content-Security-Policy").Single());
    }

    [Fact]
    public async Task A_range_request_gets_just_those_bytes()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var bytes = SomeBytes(100_000);
        var file = await UploadAsync(client, "clip.mp4", bytes);

        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/files/{file.Id}");
        request.Headers.Range = new RangeHeaderValue(50_000, 50_999);
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal("bytes 50000-50999/100000", response.Content.Headers.ContentRange?.ToString());
        Assert.Equal(bytes[50_000..51_000], await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task An_unchanged_file_is_answered_with_304()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        var file = await UploadAsync(client, "photo.png", [1, 2, 3]);
        var first = await client.GetAsync($"/api/v1/files/{file.Id}");

        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/files/{file.Id}");
        request.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        var second = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
    }

    [Fact]
    public async Task An_upload_over_the_limit_is_400_with_the_message_and_nothing_is_stored()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);

        var response = await client.PostAsync("/api/v1/files", Form(null, ("big.bin", SomeBytes((int)AetherApp.MaxFileBytes + 1))));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<UploadResponse>();
        Assert.Equal("This file is larger than the 1 MB limit.", body!.Error);
        Assert.Equal([new UploadFailure("big.bin", "This file is larger than the 1 MB limit.")], body.Failed);
        Assert.Empty(await WithFilesAsync(files => files.GetSummariesAsync(user)));
        Assert.Empty(StoredFilesOf(user));
    }

    [Fact]
    public async Task Each_file_of_several_succeeds_or_fails_on_its_own()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);

        var response = await client.PostAsync("/api/v1/files", Form(null,
            ("one.png", [1]),
            ("big.bin", SomeBytes((int)AetherApp.MaxFileBytes + 1)),
            ("empty.txt", []),
            ("two.png", [2])));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<UploadResponse>();
        Assert.Equal(["one.png", "two.png"], body!.Created.Select(f => f.Name));
        Assert.Equal(["big.bin", "empty.txt"], body.Failed.Select(f => f.Name));
        Assert.Null(body.Error);
    }

    [Fact]
    public async Task Requests_that_cant_be_used_get_a_message()
    {
        var user = await app.Database.AddUserAsync();
        var other = await app.Database.AddUserAsync();
        var othersFolder = await app.WithServicesAsync(s => s.GetRequiredService<FolderService>().CreateAsync(other, null, "Theirs"));
        var client = app.CreateClientFor(user);

        async Task<string?> ErrorOf(MultipartFormDataContent form)
        {
            var response = await client.PostAsync("/api/v1/files", form);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<UploadResponse>())?.Error;
        }

        var noFile = Form(null);
        noFile.Add(new StringContent("hello"), "comment");
        Assert.Equal("Choose a file to upload.", await ErrorOf(noFile));
        Assert.Equal("That folder doesn't exist any more.", await ErrorOf(Form(othersFolder.Id, ("a.txt", [1]))));
        var badFolder = Form(null, ("a.txt", [1]));
        badFolder.Add(new StringContent("twelve"), "folderId");
        Assert.Equal("That folder doesn't exist any more.", await ErrorOf(badFolder));
        var tooMany = Form(null, Enumerable.Range(1, FileEndpoints.MaxFilesPerRequest + 1).Select(i => ($"{i}.txt", new byte[] { 1 })).ToArray());
        Assert.Equal($"Send at most {FileEndpoints.MaxFilesPerRequest} files at a time.", await ErrorOf(tooMany));

        Assert.Empty(await WithFilesAsync(files => files.GetSummariesAsync(user)));
        Assert.Empty(await WithFilesAsync(files => files.GetSummariesAsync(other)));
    }

    [Fact]
    public async Task Uploads_go_into_the_folder_named_in_the_form()
    {
        var user = await app.Database.AddUserAsync();
        var folder = await app.WithServicesAsync(s => s.GetRequiredService<FolderService>().CreateAsync(user, null, "Photos"));

        var file = await UploadAsync(app.CreateClientFor(user), "cat.png", [1], folder.Id);

        Assert.Equal(folder.Id, file.FolderId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_name_in_any_alphabet_survives_the_round_trip(bool likeABrowser)
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);
        const string name = "Zoë's 写真 – été 😀.png";

        MultipartFormDataContent form;
        if (likeABrowser)
        {
            form = Form(null, (name, [1, 2, 3]));
        }
        else
        {
            // .NET's own way (and other HTTP libraries'): filename*=utf-8''...
            form = new MultipartFormDataContent();
            form.Add(new ByteArrayContent([1, 2, 3]), "file", name);
        }
        var response = await client.PostAsync("/api/v1/files", form);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var file = Assert.Single((await response.Content.ReadFromJsonAsync<UploadResponse>())!.Created);
        Assert.Equal(name, file.Name);

        var download = await client.GetAsync($"/api/v1/files/{file.Id}?download=1");
        var disposition = download.Content.Headers.ContentDisposition;

        Assert.Equal(name, disposition?.FileNameStar);
        // The plain filename= is the ASCII fallback for old clients.
        Assert.All(disposition!.FileName!, c => Assert.True(c < 128));
    }
}
