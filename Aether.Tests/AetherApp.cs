using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Aether.Tests;

// The real app, started in memory for endpoint tests: the real Program.cs,
// middleware and services, against a test database of its own and a temporary
// folder for uploads. Requests are signed in by TestAuthHandler instead of the
// login cookie; everything else is as in production.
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

            // The keys behind anti-forgery tokens go in the temporary folder,
            // not in the user profile where the real app keeps its own.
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
    public HttpClient CreateClientFor(int? userId, bool withAntiforgery = true)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions
        {
            // https, so the app's HTTPS redirection leaves requests alone.
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
            HandleCookies = false,
        });
        if (userId is not int id)
            return client;

        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, id.ToString(CultureInfo.InvariantCulture));
        if (withAntiforgery)
        {
            // A token has two halves: one in a cookie, one in the request (a
            // header here; a hidden form field works too). Both are made for
            // this user, exactly as the app makes them for its pages.
            var context = new DefaultHttpContext { User = TestAuthHandler.CreatePrincipal(id) };
            var tokens = Services.GetRequiredService<IAntiforgery>().GetTokens(context);
            var cookieName = Services.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.Cookie.Name;
            client.DefaultRequestHeaders.Add("Cookie", $"{cookieName}={tokens.CookieToken}");
            client.DefaultRequestHeaders.Add(tokens.HeaderName!, tokens.RequestToken);
        }
        return client;
    }

    // Runs `action` with services from the app, as one request would see them
    // (scoped services, such as FileService, need a scope).
    public async Task<T> WithServicesAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }
}

[CollectionDefinition(Name)]
public sealed class AppCollection : ICollectionFixture<AetherApp>
{
    public const string Name = "app";
}
