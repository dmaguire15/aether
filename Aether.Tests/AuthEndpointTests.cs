using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Aether.Api;
using Aether.Models;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Aether.Tests;

// /api/v1/auth: signing in with real bearer tokens, from login to refresh to
// being cut off, end to end through the real app (no test sign-in here).
[Collection(AppCollection.Name)]
public sealed class AuthEndpointTests(AetherApp app)
{
    private Task<HttpResponseMessage> LoginAsync(string email, string password) =>
        app.CreateApiClient().PostAsJsonAsync("/api/v1/auth/login", new { email, password });

    private Task<HttpResponseMessage> RefreshAsync(string refreshToken, HttpClient? client = null) =>
        (client ?? app.CreateApiClient()).PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken });

    private Task<HttpResponseMessage> MeAsync(string accessToken, HttpClient? client = null) =>
        (client ?? app.CreateApiClient(bearerToken: accessToken)).GetAsync("/api/v1/me");

    [Fact]
    public async Task Signing_in_gives_tokens_that_work()
    {
        var account = await app.CreateAccountAsync();

        var response = await LoginAsync(account.Email, account.Password);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tokens = await response.ReadAsync<AccessTokenResponse>();
        Assert.Equal("Bearer", tokens.TokenType);
        Assert.Equal(3600, tokens.ExpiresIn);
        Assert.False(string.IsNullOrEmpty(tokens.AccessToken));
        Assert.False(string.IsNullOrEmpty(tokens.RefreshToken));
        // No cookie: an app keeps its tokens itself.
        Assert.False(response.Headers.Contains("Set-Cookie"));

        var me = await MeAsync(tokens.AccessToken);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal(new MeResponse(account.Id, account.Email), await me.ReadAsync<MeResponse>());
    }

    [Fact]
    public async Task The_email_is_matched_ignoring_case_and_spaces()
    {
        var account = await app.CreateAccountAsync();

        var response = await LoginAsync("  " + account.Email.ToUpperInvariant() + " ", account.Password);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task A_wrong_password_and_an_unknown_email_get_the_same_answer()
    {
        var account = await app.CreateAccountAsync();

        var wrongPassword = await LoginAsync(account.Email, "not the password at all");
        var unknownEmail = await LoginAsync($"{Guid.NewGuid():N}@example.com", account.Password);

        var first = await wrongPassword.ErrorAsync(HttpStatusCode.Unauthorized);
        var second = await unknownEmail.ErrorAsync(HttpStatusCode.Unauthorized);
        Assert.Equal(first, second);
        Assert.False(wrongPassword.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task Five_wrong_passwords_lock_the_account_and_the_answer_gives_nothing_away()
    {
        var account = await app.CreateAccountAsync();

        var wrong = "";
        for (var attempt = 1; attempt <= 5; attempt++)
            wrong = await (await LoginAsync(account.Email, "wrong password " + attempt)).ErrorAsync(HttpStatusCode.Unauthorized);

        // Now even the right password is refused, with the same message.
        var locked = await LoginAsync(account.Email, account.Password);
        Assert.Equal(wrong, await locked.ErrorAsync(HttpStatusCode.Unauthorized));
        Assert.True(await app.WithServicesAsync(async services =>
        {
            var users = services.GetRequiredService<UserManager<AppUser>>();
            return await users.IsLockedOutAsync((await users.FindByIdAsync(account.Id.ToString(CultureInfo.InvariantCulture)))!);
        }));
    }

    [Fact]
    public async Task A_refresh_token_buys_a_new_pair()
    {
        var account = await app.CreateAccountAsync();
        var first = await app.SignInAsync(account);

        var response = await RefreshAsync(first.RefreshToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var second = await response.ReadAsync<AccessTokenResponse>();
        Assert.NotEqual(first.AccessToken, second.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await MeAsync(second.AccessToken)).StatusCode);
        // And the new refresh token works in its turn.
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(second.RefreshToken)).StatusCode);
    }

    [Fact]
    public async Task Changing_the_password_cuts_off_refresh_tokens_issued_before()
    {
        var account = await app.CreateAccountAsync();
        var tokens = await app.SignInAsync(account);
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(tokens.RefreshToken)).StatusCode);

        const string newPassword = "a brand new long password";
        await app.WithServicesAsync(async services =>
        {
            var users = services.GetRequiredService<UserManager<AppUser>>();
            var user = await users.FindByIdAsync(account.Id.ToString(CultureInfo.InvariantCulture));
            var result = await users.ChangePasswordAsync(user!, account.Password, newPassword);
            Assert.True(result.Succeeded);
            return 0;
        });

        var refused = await RefreshAsync(tokens.RefreshToken);
        Assert.Contains("expired", await refused.ErrorAsync(HttpStatusCode.Unauthorized));

        // The old password is refused, the new one works.
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(account.Email, account.Password)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(account.Email, newPassword)).StatusCode);
    }

    [Fact]
    public async Task A_deleted_account_can_neither_refresh_nor_use_its_access_token()
    {
        var account = await app.CreateAccountAsync();
        var tokens = await app.SignInAsync(account);

        await app.WithServicesAsync(async services =>
        {
            var users = services.GetRequiredService<UserManager<AppUser>>();
            await users.DeleteAsync((await users.FindByIdAsync(account.Id.ToString(CultureInfo.InvariantCulture)))!);
            return 0;
        });

        await (await RefreshAsync(tokens.RefreshToken)).ErrorAsync(HttpStatusCode.Unauthorized);
        await (await MeAsync(tokens.AccessToken)).ErrorAsync(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Tokens_only_work_for_their_own_purpose()
    {
        var account = await app.CreateAccountAsync();
        var tokens = await app.SignInAsync(account);

        // A refresh token isn't an access token, and the other way round.
        await (await MeAsync(tokens.RefreshToken)).ErrorAsync(HttpStatusCode.Unauthorized);
        await (await RefreshAsync(tokens.AccessToken)).ErrorAsync(HttpStatusCode.Unauthorized);

        // Nor is anything made up, or a real one changed by one character.
        await (await MeAsync("made-up")).ErrorAsync(HttpStatusCode.Unauthorized);
        var tampered = tokens.AccessToken[..^2] + (tokens.AccessToken[^2] == 'A' ? 'B' : 'A') + tokens.AccessToken[^1];
        await (await MeAsync(tampered)).ErrorAsync(HttpStatusCode.Unauthorized);
        await (await RefreshAsync("made-up")).ErrorAsync(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_refused_bearer_token_says_so_in_the_challenge()
    {
        var response = await MeAsync("made-up");

        await response.ErrorAsync(HttpStatusCode.Unauthorized);
        Assert.Contains("Bearer", response.Headers.WwwAuthenticate.Select(h => h.Scheme));
        Assert.Null(response.Headers.Location);
    }

    [Theory]
    [InlineData("/api/v1/auth/login", "{}")]
    [InlineData("/api/v1/auth/login", "{\"email\":\"a@example.com\"}")]
    [InlineData("/api/v1/auth/login", "{\"email\":null,\"password\":\"x\"}")]
    [InlineData("/api/v1/auth/login", "not json")]
    [InlineData("/api/v1/auth/refresh", "{}")]
    public async Task A_request_missing_its_fields_is_400(string url, string body)
    {
        var response = await app.CreateApiClient().SendRawAsync(HttpMethod.Post, url, body);

        await response.ErrorAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task An_access_token_stops_working_when_it_expires()
    {
        // An app of its own whose access tokens last no time at all.
        await using var shortLived = app.WithWebHostBuilder(builder => builder.UseSetting("Api:AccessTokenMinutes", "0"));
        var client = shortLived.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        var account = await app.CreateAccountAsync();

        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = account.Email, password = account.Password });
        var tokens = await login.ReadAsync<AccessTokenResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);

        Assert.Equal(0, tokens.ExpiresIn);
        await (await client.GetAsync("/api/v1/me")).ErrorAsync(HttpStatusCode.Unauthorized);
        // The refresh token is still good for its 30 days.
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(tokens.RefreshToken, client)).StatusCode);
    }

    [Fact]
    public async Task Too_many_sign_in_attempts_from_one_address_get_429()
    {
        // An app of its own with a small limit (the shared one's is huge).
        await using var limited = app.WithWebHostBuilder(builder => builder.UseSetting("Api:AuthRateLimit:PermitLimit", "3"));
        var client = limited.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        var account = await app.CreateAccountAsync();

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var allowed = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "nobody@example.com", password = "x" });
            Assert.Equal(HttpStatusCode.Unauthorized, allowed.StatusCode);
        }

        // Refresh counts against the same limit, and even the right password waits.
        var refused = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = account.Email, password = account.Password });
        Assert.Contains("Too many", await refused.ErrorAsync(HttpStatusCode.TooManyRequests));
        Assert.True(refused.Headers.RetryAfter is not null);
        await (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = "x" })).ErrorAsync(HttpStatusCode.TooManyRequests);

        // Only sign-in is limited.
        var signedIn = limited.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        signedIn.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, account.Id.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(HttpStatusCode.OK, (await signedIn.GetAsync("/api/v1/tree")).StatusCode);
    }

    [Fact]
    public async Task Signing_in_needs_no_antiforgery_token_even_with_a_login_cookie()
    {
        // A browser that is already signed in to the website still gets tokens.
        var account = await app.CreateAccountAsync();
        var client = app.CreateApiClient(loginCookie: await app.CreateLoginCookieAsync(account.Id));

        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = account.Email, password = account.Password });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task The_whole_api_works_with_a_real_bearer_token()
    {
        var account = await app.CreateAccountAsync();
        var tokens = await app.SignInAsync(account);
        var client = app.CreateApiClient(bearerToken: tokens.AccessToken);

        var folder = await client.CreateFolderAsync("From the phone");
        var note = await client.CreateNoteAsync("Phone note", folder.Id, "Hello #phone");
        var save = await client.PutAsJsonAsync($"/api/v1/notes/{note.Id}", new SaveNoteRequest("Hello again #phone", note.RowVersion));
        var file = await client.UploadAsync("photo.jpg", [1, 2, 3], folder.Id);
        var tree = await client.GetTreeAsync();

        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        Assert.Equal([folder.Id], tree.Folders.Select(f => f.Id));
        Assert.Equal([note.Id], tree.Notes.Select(n => n.Id));
        Assert.Equal([file.Id], tree.Files.Select(f => f.Id));
        Assert.Equal([1, 2, 3], await client.GetByteArrayAsync($"/api/v1/files/{file.Id}"));
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/folders/{folder.Id}")).StatusCode);
    }
}
