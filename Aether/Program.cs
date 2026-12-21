using Aether.Api;
using Aether.Components;
using Aether.Data;
using Aether.Models;
using Aether.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents()
    // The editor sends a note's whole text over the live connection when it
    // saves. The default limit for one message is 32 KB, which a long note exceeds.
    .AddHubOptions(options => options.MaximumReceiveMessageSize = 4 * 1024 * 1024);

builder.Services.AddScoped<ThemeState>();
builder.Services.AddScoped<CurrentUser>();
builder.Services.AddScoped<FolderService>();
builder.Services.AddScoped<NoteService>();
builder.Services.AddScoped<TrashService>();
builder.Services.AddScoped<SearchService>();
builder.Services.AddScoped<TagService>();
builder.Services.AddScoped<LinkService>();
builder.Services.AddScoped<VaultState>();
builder.Services.AddScoped<FileService>();

// One for the whole server: carries "this user's vault changed" between tabs
// and from the API to open tabs (Services/VaultEvents.cs).
builder.Services.AddSingleton<VaultEvents>();

// Uploaded files: their details go in the database, their bytes in file
// storage, which Storage:Provider picks (a local folder or Azure Blob Storage).
// A provider setting that can't work stops the app here, with a message.
var storageSection = builder.Configuration.GetSection(StorageOptions.SectionName);
builder.Services.Configure<StorageOptions>(storageSection);
builder.Services.AddSingleton(FileStorageSetup.Create(
    storageSection.Get<StorageOptions>() ?? new StorageOptions(),
    builder.Environment.ContentRootPath));

builder.Services.AddDbContextFactory<AppDbContext>(options =>
{
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection"));
});

// Accounts: users and password hashes in the database, a login cookie in the browser.
builder.Services
    .AddIdentity<AppUser, IdentityRole<int>>(options =>
    {
        // Length matters more than symbols, so require a long password and nothing else.
        options.Password.RequiredLength = 12;
        options.Password.RequireDigit = false;
        options.Password.RequireLowercase = false;
        options.Password.RequireUppercase = false;
        options.Password.RequireNonAlphanumeric = false;
        options.User.RequireUniqueEmail = true;
    })
    .AddEntityFrameworkStores<AppDbContext>();

// The login cookie answers "not signed in" by redirecting to the sign-in page,
// which is right for pages. An /api/ call gets a plain 401 (or 403) instead: a
// phone app or a script can't do anything with a sign-in form.
// (After AddIdentity, which sets up the cookie's events object first.)
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Events.OnRedirectToLogin = context => RedirectUnlessApi(context, StatusCodes.Status401Unauthorized);
    options.Events.OnRedirectToAccessDenied = context => RedirectUnlessApi(context, StatusCodes.Status403Forbidden);

    static Task RedirectUnlessApi(RedirectContext<CookieAuthenticationOptions> context, int apiStatus)
    {
        if (context.Request.Path.StartsWithSegments("/api"))
            context.Response.StatusCode = apiStatus;
        else
            context.Response.Redirect(context.RedirectUri);
        return Task.CompletedTask;
    }
});

// Lets any component ask who is signed in (AuthorizeView, CurrentUser).
builder.Services.AddCascadingAuthenticationState();

// The public API for the phone and desktop apps (Api/ApiSetup.cs): sign-in by
// bearer token next to the cookie, the policy that accepts either, a rate limit
// on sign-in, JSON settings and the OpenAPI document.
builder.Services.AddAetherApi(builder.Configuration);

var app = builder.Build();

// One-time catch-up: notes written before tags and links were indexed get their
// rows in note_tags and note_links. Does nothing once the index has rows, and
// logs instead of throwing, so it can't stop the app from starting.
using (var scope = app.Services.CreateScope())
{
    var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();
    await NoteIndex.BackfillAsync(dbFactory, app.Logger);
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();

// API errors always come back as { "error": "..." } (Api/ApiErrors.cs), then
// the sign-in endpoints' rate limit. Both before authentication, so they also
// cover its 401s and a flood of sign-in attempts costs as little as possible.
app.UseApiErrors();
app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// Signing out has to be a normal form post: clearing the login cookie needs an
// HTTP response, which a live Blazor connection doesn't have. Reading from the
// form also makes the framework check the anti-forgery token.
app.MapPost("/Account/Logout", async (SignInManager<AppUser> signIn, [FromForm] string? returnUrl) =>
{
    await signIn.SignOutAsync();
    return Results.LocalRedirect("~/Account/Login");
});

// The public API, /api/v1: sign-in, folders, notes, files, search, trash
// (Api/ApiEndpoints.cs). The website's own uploads use it too.
app.MapApiEndpoints();

// The API's OpenAPI description, at /openapi/v1.json, for generating the
// Swift app's client code. Development only: there's no need to publish a map
// of the API on the live site. A copy is kept in docs/api/openapi.json.
if (app.Environment.IsDevelopment())
    app.MapOpenApi();

app.Run();

// Lets the test project start the real app (WebApplicationFactory<Program>).
public partial class Program;
