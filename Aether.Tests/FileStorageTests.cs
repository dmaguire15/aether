using Aether.Services;
using Azure.Storage.Blobs;

namespace Aether.Tests;

// What every IFileStorage must do. The tests are written once, here, and run
// against each implementation by the small classes at the bottom of the file.
public abstract class FileStorageContract : IAsyncLifetime
{
    private IFileStorage? storage;

    // The storage under test, or null when it can't be tested on this machine
    // (then every test is reported as skipped, with SkipReason).
    protected abstract Task<IFileStorage?> CreateStorageAsync();
    protected virtual Task CleanUpAsync() => Task.CompletedTask;
    protected virtual string SkipReason => "";

    public async Task InitializeAsync() => storage = await CreateStorageAsync();
    public Task DisposeAsync() => CleanUpAsync();

    private IFileStorage Storage
    {
        get
        {
            Skip.If(storage is null, SkipReason);
            return storage!;
        }
    }

    private static string NewKey() => FileStorageKey.For(7, Guid.NewGuid());

    // The same bytes every run, so a failure can be repeated.
    private static byte[] SomeBytes(int count)
    {
        var bytes = new byte[count];
        new Random(count).NextBytes(bytes);
        return bytes;
    }

    private static async Task<byte[]> ReadAllAsync(Stream stream)
    {
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        return copy.ToArray();
    }

    [SkippableFact]
    public async Task Saved_bytes_come_back_and_can_be_deleted()
    {
        var key = NewKey();
        var bytes = SomeBytes(1000);

        await Storage.SaveAsync(key, new MemoryStream(bytes));

        await using (var stream = await Storage.OpenReadAsync(key))
        {
            Assert.NotNull(stream);
            Assert.Equal(bytes, await ReadAllAsync(stream));
        }

        await Storage.DeleteAsync(key);
        Assert.Null(await Storage.OpenReadAsync(key));
    }

    [SkippableFact]
    public async Task Opening_a_key_with_nothing_stored_gives_null()
    {
        Assert.Null(await Storage.OpenReadAsync(NewKey()));
    }

    [SkippableFact]
    public async Task Deleting_a_key_with_nothing_stored_is_not_an_error()
    {
        await Storage.DeleteAsync(NewKey());
    }

    // Several megabytes, from a stream that can't seek or tell its length:
    // that is what an upload looks like (FileService counts the bytes as they
    // pass). For Azure it is also more than one upload piece.
    [SkippableFact]
    public async Task Several_megabytes_from_an_upload_stream_survive_intact()
    {
        var key = NewKey();
        var bytes = SomeBytes(9 * 1024 * 1024 + 123);

        await Storage.SaveAsync(key, new OneWayStream(new MemoryStream(bytes)));

        await using var stream = await Storage.OpenReadAsync(key);
        Assert.NotNull(stream);
        Assert.Equal(bytes.Length, stream.Length);
        Assert.Equal(bytes, await ReadAllAsync(stream));
    }

    // Range requests (jumping into a PDF or a video) need this.
    [SkippableFact]
    public async Task An_opened_stream_can_jump_to_any_position()
    {
        var key = NewKey();
        var bytes = SomeBytes(5 * 1024 * 1024);
        await Storage.SaveAsync(key, new MemoryStream(bytes));

        await using var stream = await Storage.OpenReadAsync(key);
        Assert.NotNull(stream);
        Assert.True(stream.CanSeek);

        stream.Seek(4_000_000, SeekOrigin.Begin);
        var part = new byte[1000];
        await stream.ReadExactlyAsync(part);
        Assert.Equal(bytes[4_000_000..4_001_000], part);
    }

    [SkippableFact]
    public async Task A_save_that_fails_part_way_leaves_nothing_under_the_key()
    {
        var key = NewKey();
        // Fails after 6 MB: past Azure's first upload piece, so some blocks
        // have already been sent when it fails.
        var failing = new FailingStream(new MemoryStream(SomeBytes(8 * 1024 * 1024)), failAfter: 6 * 1024 * 1024);

        await Assert.ThrowsAnyAsync<Exception>(() => Storage.SaveAsync(key, failing));

        Assert.Null(await Storage.OpenReadAsync(key));
    }

    [SkippableFact]
    public async Task A_key_is_written_once()
    {
        var key = NewKey();
        var first = SomeBytes(100);
        await Storage.SaveAsync(key, new MemoryStream(first));

        await Assert.ThrowsAnyAsync<Exception>(() => Storage.SaveAsync(key, new MemoryStream(SomeBytes(200))));

        await using var stream = await Storage.OpenReadAsync(key);
        Assert.Equal(first, await ReadAllAsync(stream!));
    }

    [SkippableTheory]
    [InlineData("..")]
    [InlineData("../7/0f8fad5b-d9cb-469f-a165-70867728950e")]
    [InlineData("7/../../0f8fad5b-d9cb-469f-a165-70867728950e")]
    [InlineData("7/0f8fad5b-d9cb-469f-a165-70867728950e/..")]
    [InlineData("7\\0f8fad5b-d9cb-469f-a165-70867728950e")]
    [InlineData("/7/0f8fad5b-d9cb-469f-a165-70867728950e")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("\\\\server\\share\\file")]
    [InlineData("/etc/passwd")]
    [InlineData("7/0F8FAD5B-D9CB-469F-A165-70867728950E")]
    [InlineData("7/0f8fad5b-d9cb-469f-a165-70867728950e\n")]
    [InlineData("7/0f8fad5b-d9cb-469f-a165-70867728950e.tmp")]
    [InlineData("7/not-a-guid")]
    [InlineData("seven/0f8fad5b-d9cb-469f-a165-70867728950e")]
    [InlineData("")]
    public async Task Anything_but_a_storage_key_is_refused(string key)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Storage.SaveAsync(key, new MemoryStream([1, 2, 3])));
        await Assert.ThrowsAsync<ArgumentException>(() => Storage.OpenReadAsync(key));
        await Assert.ThrowsAsync<ArgumentException>(() => Storage.DeleteAsync(key));
    }

    // Reads from another stream but can't seek or say how long it is.
    private sealed class OneWayStream(Stream inner) : Stream
    {
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // Like a client that disconnects: throws once `failAfter` bytes have been read.
    private sealed class FailingStream(Stream inner, long failAfter) : Stream
    {
        private long read;

        public override int Read(byte[] buffer, int offset, int count) => Check(inner.Read(buffer, offset, count));
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Check(await inner.ReadAsync(buffer, cancellationToken));
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private int Check(int count)
        {
            read += count;
            if (read > failAfter)
                throw new IOException("The client went away.");
            return count;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

public sealed class LocalFileStorageTests : FileStorageContract
{
    private readonly TestFileStorage folder = new();

    protected override Task<IFileStorage?> CreateStorageAsync() => Task.FromResult<IFileStorage?>(folder.Storage);

    protected override Task CleanUpAsync()
    {
        folder.Dispose();
        return Task.CompletedTask;
    }

    // Local only: not even the temporary file of a failed save is left.
    [Fact]
    public async Task A_failed_save_leaves_no_temporary_file()
    {
        var key = FileStorageKey.For(7, Guid.NewGuid());
        var failing = new ThrowingStream();

        await Assert.ThrowsAsync<IOException>(() => folder.Storage.SaveAsync(key, failing));

        Assert.Empty(folder.FilesOf(7));
    }

    private sealed class ThrowingStream : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new IOException("The client went away.");
    }
}

// Runs the same tests against Azure Blob Storage, through Azurite (Microsoft's
// local emulator), when AETHER_TEST_AZURITE holds its connection string.
// Without it the tests are skipped, so a normal `dotnet test` needs nothing
// extra. To run them:
//   npx azurite --silent --location <folder> --blobPort 10000
//   set AETHER_TEST_AZURITE=UseDevelopmentStorage=true   (or a full connection string)
// Each test gets a container of its own, deleted afterwards.
public sealed class AzureBlobFileStorageTests : FileStorageContract
{
    private static readonly string? ConnectionString = Environment.GetEnvironmentVariable("AETHER_TEST_AZURITE");
    private readonly string containerName = $"aether-test-{Guid.NewGuid():N}";

    protected override string SkipReason => "Set AETHER_TEST_AZURITE to an Azurite connection string to run these.";

    protected override Task<IFileStorage?> CreateStorageAsync() =>
        Task.FromResult<IFileStorage?>(string.IsNullOrEmpty(ConnectionString)
            ? null
            : new AzureBlobFileStorage(ConnectionString, containerName));

    protected override async Task CleanUpAsync()
    {
        if (!string.IsNullOrEmpty(ConnectionString))
            await new BlobContainerClient(ConnectionString, containerName).DeleteIfExistsAsync();
    }

    [SkippableFact]
    public async Task The_container_is_created_private()
    {
        Skip.If(string.IsNullOrEmpty(ConnectionString), SkipReason);
        var storage = new AzureBlobFileStorage(ConnectionString, containerName);

        await storage.SaveAsync(FileStorageKey.For(1, Guid.NewGuid()), new MemoryStream([1]));

        var properties = await new BlobContainerClient(ConnectionString, containerName).GetPropertiesAsync();
        Assert.Equal(Azure.Storage.Blobs.Models.PublicAccessType.None, properties.Value.PublicAccess);
    }
}
