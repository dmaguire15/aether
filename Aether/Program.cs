using Aether.Components;
using Aether.Data;
using Aether.Models;
using Aether.Services;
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

// Lets any component ask who is signed in (AuthorizeView, CurrentUser).
builder.Services.AddCascadingAuthenticationState();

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

app.Run();
