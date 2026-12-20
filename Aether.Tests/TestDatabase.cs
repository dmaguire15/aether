using Aether.Data;
using Aether.Models;
using Microsoft.EntityFrameworkCore;

namespace Aether.Tests;

// A real SQL Server database, created from the migrations before the tests run
// and dropped afterwards. Real, because the things under test (row versions,
// filtered unique indexes) behave differently on stand-in databases.
//
// Uses the local SQL Server Express instance. Set AETHER_TEST_SQL to point at
// another server.
public sealed class TestDatabase : IAsyncLifetime, IDbContextFactory<AppDbContext>
{
    private readonly DbContextOptions<AppDbContext> options;

    // For the app started by AetherApp, which builds its own DbContexts.
    public string ConnectionString { get; }

    public TestDatabase()
    {
        var server = Environment.GetEnvironmentVariable("AETHER_TEST_SQL")
            ?? @"Server=.\SQLEXPRESS;Trusted_Connection=True;TrustServerCertificate=True;";

        ConnectionString = $"{server}Database=aether_test_{Guid.NewGuid():N};";
        options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(ConnectionString)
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

    // A fresh user for each test, so tests can't see each other's data.
    public async Task<int> AddUserAsync()
    {
        await using var context = CreateDbContext();
        var email = $"{Guid.NewGuid():N}@example.com";
        var user = new AppUser { UserName = email, Email = email, CreatedAt = DateTime.UtcNow };
        context.Users.Add(user);
        await context.SaveChangesAsync();
        return user.Id;
    }
}

// Puts every test class that uses the database in one group sharing one database.
[CollectionDefinition(Name)]
public sealed class DatabaseCollection : ICollectionFixture<TestDatabase>
{
    public const string Name = "database";
}
