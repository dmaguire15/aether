using Aether.Services;

namespace Aether.Tests;

// Uploading, opening, renaming and moving files. (Who may do it is in
// OwnershipTests; the trash in TrashTests.)
[Collection(DatabaseCollection.Name)]
public sealed class FileServiceTests(TestDatabase db) : IDisposable
{
    private readonly TestFileStorage store = new();
    private readonly FolderService folders = new(db);

    public void Dispose() => store.Dispose();

    private static MemoryStream Bytes(int count, byte fill = 42) => new(Enumerable.Repeat(fill, count).ToArray());

    private static async Task<byte[]> ReadAllAsync(Stream stream)
    {
        await using (stream)
        {
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy);
            return copy.ToArray();
        }
    }

    [Fact]
    public async Task An_upload_stores_the_bytes_and_the_details()
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db);
        var folder = await folders.CreateAsync(user, null, "Receipts");
        var bytes = Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray();

        var file = await files.UploadAsync(user, folder.Id, "Receipt 2026.pdf", new MemoryStream(bytes));

        Assert.Equal("Receipt 2026.pdf", file.Name);
        Assert.Equal("application/pdf", file.MimeType);
        Assert.Equal(5000, file.SizeBytes);
        Assert.Equal(folder.Id, file.FolderId);
        Assert.Equal($"{user}/{file.Id}", file.StorageKey);

        var opened = await files.OpenAsync(user, file.Id);
        Assert.NotNull(opened);
        Assert.Equal(bytes, await ReadAllAsync(opened.Content));
        Assert.Equal("Receipt 2026.pdf", (await files.GetAsync(user, file.Id))?.Name);
        Assert.Equal(["Receipt 2026.pdf"], (await files.GetSummariesAsync(user)).Select(f => f.Name));
        Assert.Single(store.FilesOf(user));
    }

    [Fact]
    public async Task A_taken_name_gets_a_number_before_the_extension()
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db);

        var first = await files.UploadAsync(user, null, "photo.jpg", Bytes(10));
        var second = await files.UploadAsync(user, null, "photo.jpg", Bytes(10));
        var third = await files.UploadAsync(user, null, "PHOTO.JPG", Bytes(10));
        var noExtension = await files.UploadAsync(user, null, "photo", Bytes(10));

        Assert.Equal("photo.jpg", first.Name);
        Assert.Equal("photo 2.jpg", second.Name);
        Assert.Equal("PHOTO 3.JPG", third.Name);
        Assert.Equal("photo", noExtension.Name);
    }

    [Fact]
    public async Task The_same_name_in_another_folder_is_fine()
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db);
        var folder = await folders.CreateAsync(user, null, "Elsewhere");

        await files.UploadAsync(user, null, "photo.jpg", Bytes(10));
        var other = await files.UploadAsync(user, folder.Id, "photo.jpg", Bytes(10));

        Assert.Equal("photo.jpg", other.Name);
    }

    [Theory]
    [InlineData(@"C:\Users\me\Pictures\cat.png", "cat.png")]
    [InlineData("/home/me/cat.png", "cat.png")]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData(@"..\..\cat.png", "cat.png")]
    [InlineData("  cat.png  ", "cat.png")]
    public async Task Only_the_last_part_of_a_path_is_kept(string sent, string expected)
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db);

        var file = await files.UploadAsync(user, null, sent, Bytes(10));

        Assert.Equal(expected, file.Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"C:\folder\")]
    [InlineData("what?.txt")]
    [InlineData("ends with a dot.")]
    public async Task A_name_that_cant_be_used_is_refused_before_anything_is_stored(string sent)
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db);

        await Assert.ThrowsAsync<VaultRuleException>(() => files.UploadAsync(user, null, sent, Bytes(10)));

        Assert.Empty(store.FilesOf(user));
        Assert.Empty(await files.GetSummariesAsync(user));
    }

    [Fact]
    public async Task A_very_long_name_is_shortened_keeping_its_extension()
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db);

        var file = await files.UploadAsync(user, null, new string('a', 300) + ".jpeg", Bytes(10));

        Assert.EndsWith("a.jpeg", file.Name);
        Assert.Equal(VaultName.MaxLength - 4, file.Name.Length);
        Assert.Equal("image/jpeg", file.MimeType);
    }

    [Theory]
    [InlineData("photo.JPG", "image/jpeg")]
    [InlineData("drawing.svg", "image/svg+xml")]
    [InlineData("page.html", "text/html")]
    [InlineData("notes.txt", "text/plain")]
    [InlineData("phone.heic", "image/heic")]
    [InlineData("data.unknownextension", "application/octet-stream")]
    [InlineData("README", "application/octet-stream")]
    public async Task The_type_comes_from_the_extension(string name, string expected)
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db);

        var file = await files.UploadAsync(user, null, name, Bytes(10));

        Assert.Equal(expected, file.MimeType);
    }

    [Fact]
    public async Task A_file_over_the_limit_is_refused_and_nothing_is_left()
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db, maxFileBytes: 1024);

        // No size stated: the bytes are counted, and the copy stops part way.
        var ex = await Assert.ThrowsAsync<VaultRuleException>(() => files.UploadAsync(user, null, "big.bin", Bytes(1025)));
        Assert.Equal("This file is larger than the 1 KB limit.", ex.Message);

        // A size stated up front: refused before reading.
        await Assert.ThrowsAsync<VaultRuleException>(() =>
            files.UploadAsync(user, null, "big.bin", new UnreadableStream(), statedLength: 1025));

        Assert.Empty(store.FilesOf(user));
        Assert.Empty(await files.GetSummariesAsync(user));
        Assert.Equal(0, (await files.GetUsageAsync(user)).UsedBytes);
    }

    [Fact]
    public async Task A_stated_size_that_is_a_lie_doesnt_get_past_the_limit()
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db, maxFileBytes: 1024);

        await Assert.ThrowsAsync<VaultRuleException>(() =>
            files.UploadAsync(user, null, "big.bin", Bytes(5000), statedLength: 10));

        Assert.Empty(store.FilesOf(user));
    }

    [Fact]
    public async Task A_file_exactly_at_the_limit_is_accepted()
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db, maxFileBytes: 1024);

        var file = await files.UploadAsync(user, null, "exact.bin", Bytes(1024));

        Assert.Equal(1024, file.SizeBytes);
    }

    [Fact]
    public async Task An_empty_file_is_refused_and_nothing_is_left()
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db);

        var ex = await Assert.ThrowsAsync<VaultRuleException>(() => files.UploadAsync(user, null, "empty.txt", new MemoryStream()));
        Assert.Equal("This file is empty.", ex.Message);

        Assert.Empty(store.FilesOf(user));
        Assert.Empty(await files.GetSummariesAsync(user));
    }

    [Fact]
    public async Task An_upload_that_would_pass_the_quota_is_refused()
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db, userQuotaBytes: 4096);
        await files.UploadAsync(user, null, "first.bin", Bytes(3072));

        // Size stated: refused before reading.
        var early = await Assert.ThrowsAsync<VaultRuleException>(() =>
            files.UploadAsync(user, null, "second.bin", new UnreadableStream(), statedLength: 2048));
        // No size stated: only known once the bytes are stored, which are then deleted.
        var late = await Assert.ThrowsAsync<VaultRuleException>(() =>
            files.UploadAsync(user, null, "second.bin", Bytes(2048)));

        Assert.Equal("There isn't room for this file: you've used 3 KB of your 4 KB.", early.Message);
        Assert.Equal(early.Message, late.Message);
        Assert.Single(store.FilesOf(user));
        Assert.Equal(["first.bin"], (await files.GetSummariesAsync(user)).Select(f => f.Name));

        // What fits still goes in.
        await files.UploadAsync(user, null, "third.bin", Bytes(1024));
    }

    [Fact]
    public async Task Trashed_files_count_against_the_quota()
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db, userQuotaBytes: 4096);
        var old = await files.UploadAsync(user, null, "old.bin", Bytes(3072));
        await files.TrashAsync(user, old.Id);

        await Assert.ThrowsAsync<VaultRuleException>(() => files.UploadAsync(user, null, "new.bin", Bytes(2048)));

        Assert.Equal(new StorageUsage(3072, 4096, 25L * 1024 * 1024), await files.GetUsageAsync(user));
    }

    [Fact]
    public async Task Uploads_finishing_at_the_same_moment_cant_together_pass_the_quota()
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db, userQuotaBytes: 10_000);

        // Each fits on its own; any two together don't.
        var uploads = Enumerable.Range(1, 4).Select(async i =>
        {
            try
            {
                await files.UploadAsync(user, null, "same.bin", Bytes(6000));
                return true;
            }
            catch (VaultRuleException)
            {
                return false;
            }
        });
        var results = await Task.WhenAll(uploads);

        Assert.Single(results, ok => ok);
        Assert.Single(store.FilesOf(user));
        Assert.Equal(6000, (await files.GetUsageAsync(user)).UsedBytes);
    }

    [Fact]
    public async Task Uploading_into_a_missing_or_trashed_folder_is_refused()
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db);
        var folder = await folders.CreateAsync(user, null, "Gone");
        await folders.TrashAsync(user, folder.Id);

        await Assert.ThrowsAsync<VaultRuleException>(() => files.UploadAsync(user, folder.Id, "a.txt", Bytes(10)));
        await Assert.ThrowsAsync<VaultRuleException>(() => files.UploadAsync(user, 999_999, "a.txt", Bytes(10)));

        Assert.Empty(store.FilesOf(user));
    }

    [Fact]
    public async Task A_file_whose_bytes_are_missing_is_treated_as_not_found()
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db);
        var file = await files.UploadAsync(user, null, "lost.txt", Bytes(10));
        await store.Storage.DeleteAsync(file.StorageKey);

        Assert.Null(await files.OpenAsync(user, file.Id));
    }

    [Fact]
    public async Task Renaming_keeps_whatever_extension_is_typed()
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db);
        var file = await files.UploadAsync(user, null, "photo.jpg", Bytes(10));

        Assert.True(await files.RenameAsync(user, file.Id, "  Holiday.png  "));
        Assert.Equal("Holiday.png", (await files.GetAsync(user, file.Id))?.Name);

        Assert.True(await files.RenameAsync(user, file.Id, "No extension"));
        var after = await files.GetAsync(user, file.Id);
        Assert.Equal("No extension", after?.Name);
        // The type was decided at upload; a rename doesn't change it.
        Assert.Equal("image/jpeg", after?.MimeType);
    }

    [Fact]
    public async Task Renaming_follows_the_name_rules()
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db);
        var file = await files.UploadAsync(user, null, "a.txt", Bytes(10));
        await files.UploadAsync(user, null, "b.txt", Bytes(10));

        await Assert.ThrowsAsync<VaultRuleException>(() => files.RenameAsync(user, file.Id, "B.TXT"));
        await Assert.ThrowsAsync<VaultRuleException>(() => files.RenameAsync(user, file.Id, "a/b.txt"));
        await Assert.ThrowsAsync<VaultRuleException>(() => files.RenameAsync(user, file.Id, " "));
        Assert.True(await files.RenameAsync(user, file.Id, "a.txt"));
        Assert.True(await files.RenameAsync(user, file.Id, "A.TXT"));
        Assert.False(await files.RenameAsync(user, Guid.NewGuid(), "c.txt"));
    }

    [Fact]
    public async Task Moving_follows_the_folder_and_name_rules()
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db);
        var folder = await folders.CreateAsync(user, null, "Photos");
        var trashed = await folders.CreateAsync(user, null, "Old");
        await folders.TrashAsync(user, trashed.Id);
        var file = await files.UploadAsync(user, null, "cat.png", Bytes(10));
        await files.UploadAsync(user, folder.Id, "dog.png", Bytes(10));
        var clash = await files.UploadAsync(user, null, "dog.png", Bytes(10));

        Assert.True(await files.MoveAsync(user, file.Id, folder.Id));
        Assert.Equal(folder.Id, (await files.GetAsync(user, file.Id))?.FolderId);
        Assert.True(await files.MoveAsync(user, file.Id, folder.Id));

        await Assert.ThrowsAsync<VaultRuleException>(() => files.MoveAsync(user, clash.Id, folder.Id));
        await Assert.ThrowsAsync<VaultRuleException>(() => files.MoveAsync(user, clash.Id, trashed.Id));
        Assert.False(await files.MoveAsync(user, Guid.NewGuid(), null));

        // The bytes never moved: the storage key doesn't mention the folder.
        var opened = await files.OpenAsync(user, file.Id);
        Assert.Equal(10, (await ReadAllAsync(opened!.Content)).Length);
    }

    [Fact]
    public async Task A_trashed_file_cant_be_got_or_opened()
    {
        var user = await db.AddUserAsync();
        var files = store.CreateService(db);
        var file = await files.UploadAsync(user, null, "bin.txt", Bytes(10));

        Assert.True(await files.TrashAsync(user, file.Id));

        Assert.Null(await files.GetAsync(user, file.Id));
        Assert.Null(await files.OpenAsync(user, file.Id));
        Assert.Empty(await files.GetSummariesAsync(user));
        Assert.False(await files.RenameAsync(user, file.Id, "x.txt"));
        Assert.False(await files.MoveAsync(user, file.Id, null));
        // Nothing is purged yet: the bytes stay for a restore.
        Assert.Single(store.FilesOf(user));
    }

    // Throws if anything tries to read it: proves a refusal came before reading.
    private sealed class UnreadableStream : MemoryStream
    {
        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Read");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Read");
    }
}

// The small rules behind files, without a database.
public class FileRulesTests
{
    [Theory]
    [InlineData("photo.jpg", "photo", ".jpg")]
    [InlineData("archive.tar.gz", "archive.tar", ".gz")]
    [InlineData("README", "README", "")]
    [InlineData(".gitignore", ".gitignore", "")]
    [InlineData("Invoice #3.pdf", "Invoice #3", ".pdf")]
    public void A_name_splits_at_its_last_dot(string name, string stem, string extension)
    {
        Assert.Equal((stem, extension), VaultName.SplitExtension(name));
    }

    [Fact]
    public void Unique_file_names_number_before_the_extension()
    {
        Assert.Equal("a.txt", VaultName.UniqueFileName("a.txt", ["b.txt"]));
        Assert.Equal("a 2.txt", VaultName.UniqueFileName("a.txt", ["a.txt"]));
        Assert.Equal("a 3.txt", VaultName.UniqueFileName("a.txt", ["A.TXT", "a 2.txt"]));
        Assert.Equal(".env 2", VaultName.UniqueFileName(".env", [".env"]));
    }

    [Theory]
    [InlineData(0, "0 bytes")]
    [InlineData(1, "1 byte")]
    [InlineData(1023, "1023 bytes")]
    [InlineData(1024, "1 KB")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(25L * 1024 * 1024, "25 MB")]
    [InlineData(1024L * 1024 * 1024, "1 GB")]
    public void Sizes_read_like_people_write_them(long bytes, string expected)
    {
        Assert.Equal(expected, FileService.FormatSize(bytes));
    }

    [Theory]
    [InlineData("image/png", true)]
    [InlineData("image/jpeg", true)]
    [InlineData("image/gif", true)]
    [InlineData("image/webp", true)]
    [InlineData("image/avif", true)]
    [InlineData("image/bmp", true)]
    [InlineData("application/pdf", true)]
    [InlineData("text/plain", true)]
    [InlineData("video/mp4", true)]
    [InlineData("audio/mpeg", true)]
    [InlineData("image/svg+xml", false)]
    [InlineData("text/html", false)]
    [InlineData("application/xhtml+xml", false)]
    [InlineData("text/xml", false)]
    [InlineData("application/xml", false)]
    [InlineData("text/javascript", false)]
    [InlineData("text/css", false)]
    [InlineData("text/markdown", false)]
    [InlineData("image/x-icon", false)]
    [InlineData("application/octet-stream", false)]
    public void Only_safe_types_are_shown_in_the_tab(string mimeType, bool inline)
    {
        Assert.Equal(inline, FileTypes.CanShowInline(mimeType));
    }

    [Fact]
    public void Only_pixel_images_are_embedded_as_pictures()
    {
        Assert.True(FileTypes.IsRasterImage("image/png"));
        Assert.False(FileTypes.IsRasterImage("image/svg+xml"));
        Assert.False(FileTypes.IsRasterImage("application/pdf"));
    }

    [Fact]
    public void An_unknown_storage_provider_stops_the_app_with_a_clear_message()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            FileStorageSetup.Create(new StorageOptions { Provider = "Dropbox" }, Path.GetTempPath()));

        Assert.Contains("Storage:Provider is \"Dropbox\"", ex.Message);
        Assert.Contains("\"Local\" or \"AzureBlob\"", ex.Message);
    }

    [Fact]
    public void Azure_without_a_connection_string_stops_the_app_with_a_clear_message()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            FileStorageSetup.Create(new StorageOptions { Provider = "AzureBlob" }, Path.GetTempPath()));

        Assert.Contains("Storage:Azure:ConnectionString", ex.Message);
    }

    [Fact]
    public void The_providers_are_chosen_by_name()
    {
        Assert.IsType<LocalFileStorage>(FileStorageSetup.Create(new StorageOptions(), Path.GetTempPath()));
        Assert.IsType<AzureBlobFileStorage>(FileStorageSetup.Create(
            new StorageOptions { Provider = "azureblob", Azure = { ConnectionString = "UseDevelopmentStorage=true" } },
            Path.GetTempPath()));
    }
}
