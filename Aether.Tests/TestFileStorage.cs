using Aether.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Aether.Tests;

// Real file storage for service tests: a LocalFileStorage in a new temporary
// folder, deleted when the test is done. Real rather than a stand-in, so a test
// can look at the folder and see exactly what an upload left behind.
public sealed class TestFileStorage : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "aether-tests", Guid.NewGuid().ToString("N"));

    public IFileStorage Storage { get; }

    public TestFileStorage()
    {
        Storage = new LocalFileStorage(Root);
    }

    // A FileService over the shared test database and this folder. The limits
    // default to the app's own; tests about limits pass small ones.
    public FileService CreateService(
        TestDatabase db, long maxFileBytes = 25L * 1024 * 1024, long userQuotaBytes = 1024L * 1024 * 1024)
    {
        var settings = new StorageOptions { MaxFileBytes = maxFileBytes, UserQuotaBytes = userQuotaBytes };
        return new FileService(db, Storage, Options.Create(settings), NullLogger<FileService>.Instance);
    }

    // Every file stored for the user, half-written temporary ones included.
    public string[] FilesOf(int userId)
    {
        var folder = Path.Combine(Root, userId.ToString());
        return Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
    }

    public void Dispose()
    {
        if (Directory.Exists(Root))
            Directory.Delete(Root, recursive: true);
    }
}
