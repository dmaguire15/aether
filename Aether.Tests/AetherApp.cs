using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Aether.Api;
using Aether.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Aether.Tests;

// The real app, started in memory for endpoint tests: the real Program.cs,
// middleware and services, against a test database of its own and a temporary
// folder for uploads. Most requests are signed in by TestAuthHandler instead
// of the login cookie; everything else is as in production. Tests about
// signing in itself use the real thing: a real login cookie
// (CreateLoginCookieAsync) or real bearer tokens (SignInAsync).
//
// One instance is shared by every test class in the "app" collection.
public sealed class AetherApp : WebApplicationFactory<Program>, IAsyncLifetime
{
    // Small, so tests about the limit don't have to send 25 MB.
    public const long MaxFileBytes = 1024 * 1024;

    private readonly string root = Path.Combine(Path.GetTempPath(), "aether-tests", Guid.NewGuid().ToString("N"));

    public TestDatabase Database { get; } = new();

    // Where the app's LocalFileStorage keeps uploads.
    public string StorageRoot => Path.Combine(root, "files");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // "Testing", not "Development": appsettings.Development.json points at
        // the owner's development database, which these tests must never touch.
        // With no connection string of its own, a mistake here fails loudly.
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:DefaultConnection", Database.ConnectionString);
        builder.UseSetting("Storage:Provider", "Local");
        builder.UseSetting("Storage:LocalPath", StorageRoot);
        builder.UseSetting("Storage:MaxFileBytes", MaxFileBytes.ToString(CultureInfo.InvariantCulture));

        // Every test request comes from the same (missing) address, so the real
        // limit on sign-in requests would trip within a few tests. The tests
        // about that limit start an app of their own with a small one.
        builder.UseSetting("Api:AuthRateLimit:PermitLimit", "1000000");

        builder.ConfigureTestServices(services =>
        {
            // Who a request is from comes from the test scheme. What happens
            // when nobody is signed in is still the login cookie's answer (the
            // challenge scheme is left alone), so the "401, not a redirect"
            // rule in Program.cs is what the tests see.
            services.AddAuthentication()
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, null);
            services.PostConfigure<AuthenticationOptions>(options =>
                options.DefaultAuthenticateScheme = TestAuthHandler.SchemeName);

            // The API's policy names the ways in it accepts (the cookie and
            // bearer tokens); add the test scheme to them. It stands in for the
            // cookie, and gets the cookie's treatment: like any way in other
            // than a bearer token, a change it lets in needs an anti-forgery
            // token (Api/ApiAntiforgery.cs).
            services.PostConfigure<AuthorizationOptions>(options =>
            {
                var api = options.GetPolicy(ApiSetup.PolicyName)!;
                options.AddPolicy(ApiSetup.PolicyName, new AuthorizationPolicyBuilder(api)
                    .AddAuthenticationSchemes(TestAuthHandler.SchemeName)
                    .Build());
            });

            // The keys behind anti-forgery tokens, login cookies and bearer
            // tokens go in the temporary folder, not in the user profile where
            // the real app keeps its own.
            services.AddDataProtection()
                .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(root, "keys")));
        });
    }

    public async Task InitializeAsync()
    {
        await Database.InitializeAsync();
        // Start the app now, so a start-up failure shows up as one clear error.
        _ = Server;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
        await Database.DisposeAsync();
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }

    // A client for the app. userId null = not signed in. A signed-in client
    // also carries an anti-forgery token, as a page of the app would, unless
    // withAntiforgery is false.
    public HttpClient CreateClientFor(int? userId, bool withAntiforgery = true) =>
        CreateApiClient(testUser: userId, antiforgeryFor: withAntiforgery ? userId : null);

    // A client put together from parts, for the tests about how requests are
    // signed in. Each part is left out when null:
    //   testUser        signed in by the test scheme as this user
    //   loginCookie     a real login cookie ("name=value", CreateLoginCookieAsync)
    //   bearerToken     "Authorization: Bearer <token>"
    //   antiforgeryFor  an anti-forgery token made for this user, both halves
    public HttpClient CreateApiClient(
        int? testUser = null, string? loginCookie = null, string? bearerToken = null, int? antiforgeryFor = null)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions
        {
            // https, so the app's HTTPS redirection leaves requests alone.
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
            HandleCookies = false,
        });

        var cookies = new List<string>();
        if (testUser is int id)
            client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, id.ToString(CultureInfo.InvariantCulture));
        if (loginCookie is not null)
            cookies.Add(loginCookie);
        if (bearerToken is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        if (antiforgeryFor is int tokenUser)
        {
            // A token has two halves: one in a cookie, one in the request (a
            // header here; a hidden form field works too). Both are made for
            // this user, exactly as the app makes them for its pages.
            var tokens = CreateAntiforgeryTokens(tokenUser);
            cookies.Add(tokens.Cookie);
            client.DefaultRequestHeaders.Add(tokens.HeaderName, tokens.RequestToken);
        }
        if (cookies.Count > 0)
            client.DefaultRequestHeaders.Add("Cookie", string.Join("; ", cookies));
        return client;
    }

    // An anti-forgery token for the user: the cookie half ("name=value"), and
    // the request half with the header (or form field) it goes in.
    public (string Cookie, string HeaderName, string FormFieldName, string RequestToken) CreateAntiforgeryTokens(int userId)
    {
        var context = new DefaultHttpContext { User = TestAuthHandler.CreatePrincipal(userId) };
        var tokens = Services.GetRequiredService<IAntiforgery>().GetTokens(context);
        var cookieName = Services.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.Cookie.Name;
        return ($"{cookieName}={tokens.CookieToken}", tokens.HeaderName!, tokens.FormFieldName, tokens.RequestToken!);
    }

    // A real login cookie for the user ("name=value"), sealed with the app's
    // own cookie settings and keys, exactly as the sign-in page's cookie is.
    // The app's cookie handler reads it like any other.
    public Task<string> CreateLoginCookieAsync(int userId) => WithServicesAsync(async services =>
    {
        var users = services.GetRequiredService<UserManager<AppUser>>();
        var user = await users.FindByIdAsync(userId.ToString(CultureInfo.InvariantCulture))
            ?? throw new InvalidOperationException($"No user {userId}.");
        var principal = await services.GetRequiredService<SignInManager<AppUser>>().CreateUserPrincipalAsync(user);

        var cookie = services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(IdentityConstants.ApplicationScheme);
        var now = DateTimeOffset.UtcNow;
        var ticket = new AuthenticationTicket(
            principal,
            new AuthenticationProperties { IssuedUtc = now, ExpiresUtc = now.AddHours(1) },
            IdentityConstants.ApplicationScheme);
        return $"{cookie.Cookie.Name}={cookie.TicketDataFormat.Protect(ticket)}";
    });

    // A user with a real password, made the way the sign-up page makes one
    // (so lockout and the security stamp are set up as for a real account).
    public Task<TestAccount> CreateAccountAsync() => WithServicesAsync(async services =>
    {
        var email = $"{Guid.NewGuid():N}@example.com";
        var password = $"pw-{Guid.NewGuid():N}";
        var user = new AppUser { UserName = email, Email = email, CreatedAt = DateTime.UtcNow };
        var result = await services.GetRequiredService<UserManager<AppUser>>().CreateAsync(user, password);
        if (!result.Succeeded)
            throw new InvalidOperationException(string.Join(" ", result.Errors.Select(e => e.Description)));
        return new TestAccount(user.Id, email, password);
    });

    // Signs in through POST /api/v1/auth/login, as the phone app does.
    public async Task<AccessTokenResponse> SignInAsync(TestAccount account)
    {
        var response = await CreateApiClient().PostAsJsonAsync(
            "/api/v1/auth/login", new { email = account.Email, password = account.Password });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AccessTokenResponse>())!;
    }

    // Runs `action` with services from the app, as one request would see them
    // (scoped services, such as FileService, need a scope).
    public async Task<T> WithServicesAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }
}

public sealed record TestAccount(int Id, string Email, string Password);

[CollectionDefinition(Name)]
public sealed class AppCollection : ICollectionFixture<AetherApp>
{
    public const string Name = "app";
}
