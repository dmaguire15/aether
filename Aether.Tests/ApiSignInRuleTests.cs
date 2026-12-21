using System.Net;
using System.Net.Http.Json;
using Aether.Api;

namespace Aether.Tests;

// Who may call /api/v1, and the anti-forgery rule: a change let in by the
// login cookie needs an anti-forgery token, one let in by a bearer token
// doesn't. These use a real login cookie and real bearer tokens.
[Collection(AppCollection.Name)]
public sealed class ApiSignInRuleTests(AetherApp app)
{
    // Every endpoint that needs signing in, with a body where it takes one.
    public static TheoryData<string, string> SignedInEndpoints => new()
    {
        { "GET", "/api/v1/me" },
        { "GET", "/api/v1/tree" },
        { "POST", "/api/v1/folders" },
        { "PATCH", "/api/v1/folders/1" },
        { "DELETE", "/api/v1/folders/1" },
        { "POST", "/api/v1/notes" },
        { "GET", "/api/v1/notes/1" },
        { "PUT", "/api/v1/notes/1" },
        { "PATCH", "/api/v1/notes/1" },
        { "DELETE", "/api/v1/notes/1" },
        { "GET", "/api/v1/notes/1/backlinks" },
        { "GET", "/api/v1/files" },
        { "POST", "/api/v1/files" },
        { "GET", "/api/v1/files/usage" },
        { "GET", "/api/v1/files/0f8fad5b-d9cb-469f-a165-70867728950e" },
        { "PATCH", "/api/v1/files/0f8fad5b-d9cb-469f-a165-70867728950e" },
        { "DELETE", "/api/v1/files/0f8fad5b-d9cb-469f-a165-70867728950e" },
        { "GET", "/api/v1/search?q=a" },
        { "GET", "/api/v1/tags" },
        { "GET", "/api/v1/tags/project/alpha" },
        { "GET", "/api/v1/graph" },
        { "GET", "/api/v1/trash" },
        { "POST", "/api/v1/trash/restore" },
    };

    private static HttpRequestMessage Request(string method, string url)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (url == "/api/v1/files" && method == "POST")
            request.Content = new MultipartFormDataContent { { new ByteArrayContent([1]), "file", "a.txt" } };
        else if (method is "POST" or "PUT" or "PATCH")
            request.Content = JsonContent.Create(new { content = "x", rowVersion = "AAAAAAAAB9E=", kind = "note", id = 1 });
        return request;
    }

    [Theory]
    [MemberData(nameof(SignedInEndpoints))]
    public async Task Without_signing_in_every_endpoint_answers_401_with_the_error_body(string method, string url)
    {
        var response = await app.CreateApiClient().SendAsync(Request(method, url));

        Assert.Equal("You need to sign in.", await response.ErrorAsync(HttpStatusCode.Unauthorized));
        Assert.Null(response.Headers.Location);
    }

    [Theory]
    [MemberData(nameof(SignedInEndpoints))]
    public async Task A_made_up_bearer_token_is_401_too(string method, string url)
    {
        var response = await app.CreateApiClient(bearerToken: "made-up").SendAsync(Request(method, url));

        await response.ErrorAsync(HttpStatusCode.Unauthorized);
        Assert.Null(response.Headers.Location);
    }

    // ----- The anti-forgery rule, with the real login cookie and real tokens -----

    private async Task<(TestAccount Account, string Cookie, string Bearer)> SignedInAccountAsync()
    {
        var account = await app.CreateAccountAsync();
        return (account, await app.CreateLoginCookieAsync(account.Id), (await app.SignInAsync(account)).AccessToken);
    }

    private static Task<HttpResponseMessage> CreateFolderAsync(HttpClient client, string name) =>
        client.PostAsJsonAsync("/api/v1/folders", new { name });

    private async Task<List<string>> FolderNamesAsync(int userId) =>
        (await app.CreateClientFor(userId).GetTreeAsync()).Folders.Select(f => f.Name).ToList();

    [Fact]
    public async Task Cookie_with_the_token_may_change_things()
    {
        var (account, cookie, _) = await SignedInAccountAsync();
        var client = app.CreateApiClient(loginCookie: cookie, antiforgeryFor: account.Id);

        Assert.Equal(HttpStatusCode.Created, (await CreateFolderAsync(client, "Mine")).StatusCode);
        Assert.Equal(["Mine"], await FolderNamesAsync(account.Id));
    }

    [Fact]
    public async Task Cookie_without_the_token_is_refused_and_nothing_changes()
    {
        var (account, cookie, _) = await SignedInAccountAsync();
        var client = app.CreateApiClient(loginCookie: cookie);

        var response = await CreateFolderAsync(client, "Forged");

        Assert.Contains("security token", await response.ErrorAsync(HttpStatusCode.BadRequest));
        Assert.Empty(await FolderNamesAsync(account.Id));
        // Reading needs no token.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/tree")).StatusCode);
    }

    [Fact]
    public async Task Cookie_without_the_token_is_refused_for_every_kind_of_change()
    {
        var (account, cookie, _) = await SignedInAccountAsync();
        var owner = app.CreateClientFor(account.Id);
        var folder = await owner.CreateFolderAsync("Keep");
        var note = await owner.CreateNoteAsync("Keep", content: "original");
        var file = await owner.UploadAsync("keep.txt", [1]);
        var client = app.CreateApiClient(loginCookie: cookie);

        await (await client.PatchAsJsonAsync($"/api/v1/folders/{folder.Id}", new { name = "Renamed" })).ErrorAsync(HttpStatusCode.BadRequest);
        await (await client.DeleteAsync($"/api/v1/folders/{folder.Id}")).ErrorAsync(HttpStatusCode.BadRequest);
        await (await client.PutAsJsonAsync($"/api/v1/notes/{note.Id}", new { content = "forged", rowVersion = note.RowVersion })).ErrorAsync(HttpStatusCode.BadRequest);
        await (await client.DeleteAsync($"/api/v1/notes/{note.Id}")).ErrorAsync(HttpStatusCode.BadRequest);
        await (await client.PatchAsJsonAsync($"/api/v1/files/{file.Id}", new { name = "x.txt" })).ErrorAsync(HttpStatusCode.BadRequest);
        await (await client.DeleteAsync($"/api/v1/files/{file.Id}")).ErrorAsync(HttpStatusCode.BadRequest);
        var upload = new MultipartFormDataContent { { new ByteArrayContent([1]), "file", "forged.txt" } };
        await (await client.PostAsync("/api/v1/files", upload)).ErrorAsync(HttpStatusCode.BadRequest);
        await (await client.PostAsJsonAsync("/api/v1/trash/restore", new { kind = "note", id = note.Id })).ErrorAsync(HttpStatusCode.BadRequest);

        var tree = await owner.GetTreeAsync();
        Assert.Equal(["Keep"], tree.Folders.Select(f => f.Name));
        Assert.Equal(["keep.txt"], tree.Files.Select(f => f.Name));
        Assert.Equal("original", (await owner.GetFromJsonAsync<NoteResponse>($"/api/v1/notes/{note.Id}", ApiTestHelpers.Json))!.Content);
    }

    [Fact]
    public async Task Bearer_without_the_token_may_change_things()
    {
        var (account, _, bearer) = await SignedInAccountAsync();
        var client = app.CreateApiClient(bearerToken: bearer);

        Assert.Equal(HttpStatusCode.Created, (await CreateFolderAsync(client, "From the phone")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync("/api/v1/files",
            new MultipartFormDataContent { { new ByteArrayContent([1]), "file", "photo.jpg" } })).StatusCode);
        Assert.Equal(["From the phone"], await FolderNamesAsync(account.Id));
    }

    [Fact]
    public async Task Bearer_with_a_token_may_change_things_too()
    {
        // The token isn't needed, and isn't held against the request either,
        // even when it was made for someone else.
        var (account, _, bearer) = await SignedInAccountAsync();
        var stranger = await app.Database.AddUserAsync();

        var withOwnToken = app.CreateApiClient(bearerToken: bearer, antiforgeryFor: account.Id);
        var withOthersToken = app.CreateApiClient(bearerToken: bearer, antiforgeryFor: stranger);

        Assert.Equal(HttpStatusCode.Created, (await CreateFolderAsync(withOwnToken, "One")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await CreateFolderAsync(withOthersToken, "Two")).StatusCode);
    }

    [Fact]
    public async Task Cookie_plus_a_made_up_bearer_header_still_needs_the_token()
    {
        // The case a forged request could try: the browser adds the cookie, the
        // attacker adds an Authorization header hoping to look like an app.
        var (account, cookie, _) = await SignedInAccountAsync();
        var client = app.CreateApiClient(loginCookie: cookie, bearerToken: "made-up");

        await (await CreateFolderAsync(client, "Forged")).ErrorAsync(HttpStatusCode.BadRequest);
        Assert.Empty(await FolderNamesAsync(account.Id));
    }

    [Fact]
    public async Task Cookie_plus_a_real_bearer_token_still_needs_the_token()
    {
        // Whenever the cookie vouches for a request, the token is required,
        // whatever else the request carries: the user's own bearer token...
        var (account, cookie, bearer) = await SignedInAccountAsync();
        var both = app.CreateApiClient(loginCookie: cookie, bearerToken: bearer);
        await (await CreateFolderAsync(both, "Forged")).ErrorAsync(HttpStatusCode.BadRequest);

        // ...or another user's.
        var (_, _, otherBearer) = await SignedInAccountAsync();
        var mixed = app.CreateApiClient(loginCookie: cookie, bearerToken: otherBearer);
        await (await CreateFolderAsync(mixed, "Forged")).ErrorAsync(HttpStatusCode.BadRequest);

        Assert.Empty(await FolderNamesAsync(account.Id));

        // With the token, it goes through.
        var withToken = app.CreateApiClient(loginCookie: cookie, bearerToken: bearer, antiforgeryFor: account.Id);
        Assert.Equal(HttpStatusCode.Created, (await CreateFolderAsync(withToken, "Fine")).StatusCode);
    }

    [Fact]
    public async Task An_upload_form_may_carry_the_token_as_a_form_field()
    {
        var (account, cookie, _) = await SignedInAccountAsync();
        var tokens = app.CreateAntiforgeryTokens(account.Id);
        var client = app.CreateApiClient(loginCookie: cookie + "; " + tokens.Cookie);

        var form = new MultipartFormDataContent
        {
            { new StringContent(tokens.RequestToken), tokens.FormFieldName },
            { new ByteArrayContent([1, 2]), "file", "scan.pdf" },
        };
        var response = await client.PostAsync("/api/v1/files", form);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Another_users_token_doesnt_do_for_a_cookie()
    {
        var (account, cookie, _) = await SignedInAccountAsync();
        var stranger = await app.Database.AddUserAsync();
        var client = app.CreateApiClient(loginCookie: cookie, antiforgeryFor: stranger);

        await (await CreateFolderAsync(client, "Forged")).ErrorAsync(HttpStatusCode.BadRequest);
        Assert.Empty(await FolderNamesAsync(account.Id));
    }
}
