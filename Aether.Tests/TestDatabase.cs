using Aether.Data;
using Aether.Models;
using Microsoft.EntityFrameworkCore;

namespace Aether.Tests;

// A real SQL Server database, created from the migrations before the tests in a
// class run and dropped afterwards. Real, because the things under test (row
// versions, filtered unique indexes) behave differently on stand-in databases.
//
// Uses the local SQL Server Express instance. Set AETHER_TEST_SQL to point at
// another server.
public sealed class TestDatabase : IAsyncLifetime, IDbContextFactory<AppDbContext>
{
    private readonly DbContextOptions<AppDbContext> options;

    public TestDatabase()
    {
        var server = Environment.GetEnvironmentVariable("AETHER_TEST_SQL")
            ?? @"Server=.\SQLEXPRESS;Trusted_Connection=True;TrustServerCertificate=True;";

        options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer($"{server}Database=aether_test_{Guid.NewGuid():N};")
            .Options;
    }

    public AppDbContext CreateDbContext() => new(options);

    public async Task InitializeAsync()
    {
        await using var context = CreateDbContext();
        await context.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        await using var context = CreateDbContext();
        await context.Database.EnsureDeletedAsync();
    }

    public async Task<int> AddUserAsync(string email)
    {
        await using var context = CreateDbContext();
        var user = new AppUser { UserName = email, Email = email, CreatedAt = DateTime.UtcNow };
        context.Users.Add(user);
        await context.SaveChangesAsync();
        return user.Id;
    }

    public async Task<Folder> AddFolderAsync(int userId, string name, bool trashed = false)
    {
        await using var context = CreateDbContext();
        var now = DateTime.UtcNow;
        var folder = new Folder
        {
            UserId = userId,
            Name = name,
            CreatedAt = now,
            UpdatedAt = now,
            DeletedAt = trashed ? now : null,
        };
        context.Folders.Add(folder);
        await context.SaveChangesAsync();
        return folder;
    }

    public async Task<Note> AddNoteAsync(int userId, int? folderId, string title, bool trashed = false)
    {
        await using var context = CreateDbContext();
        var now = DateTime.UtcNow;
        var note = new Note
        {
            UserId = userId,
            FolderId = folderId,
            Title = title,
            Content = "text",
            CreatedAt = now,
            UpdatedAt = now,
            DeletedAt = trashed ? now : null,
        };
        context.Notes.Add(note);
        await context.SaveChangesAsync();
        return note;
    }
}
