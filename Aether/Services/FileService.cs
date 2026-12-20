using System.Globalization;
using Aether.Data;
using Aether.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Aether.Services;

// A file's details together with its bytes, open for reading. Whoever gets
// one disposes Content (the download endpoint hands it to the response, which
// does).
public sealed record OpenedFile(StoredFile File, Stream Content);

// How much a user has stored and may store. MaxFileBytes is there so a client
// can refuse a too-big file before sending it.
public sealed record StorageUsage(long UsedBytes, long QuotaBytes, long MaxFileBytes);

// Uploaded files. Same rules as NoteService: every method takes the signed-in
// user's id first and filters by it, false/null means "no such file for this
// user", VaultRuleException means a broken rule.
//
// Names are unique among the files of one folder, but files and notes don't
// share a namespace: a note "Plan" and a file "Plan.pdf" sit side by side, and
// so could a note "Plan" and a file literally named "Plan.md". That last pair
// (and a file and a folder with the same name) will collide when the vault is
// mirrored to a folder on disk in a later phase, which will have to rename one
// of them on the way out. Left as is for now.
public class FileService(
    IDbContextFactory<AppDbContext> factory,
    IFileStorage storage,
    IOptions<StorageOptions> options,
    ILogger<FileService> logger)
{
    private readonly StorageOptions settings = options.Value;

    // Every live file of the user, ordered by name.
    public async Task<List<FileSummary>> GetSummariesAsync(int userId)
    {
        await using var context = await factory.CreateDbContextAsync();
        return await context.Files
            .Where(f => f.UserId == userId)
            .OrderBy(f => f.Name)
            .Select(f => new FileSummary(f.Id, f.FolderId, f.Name, f.MimeType, f.SizeBytes))
            .ToListAsync();
    }

    // Null when the file does not exist, is in the trash, or belongs to someone else.
    public async Task<StoredFile?> GetAsync(int userId, Guid fileId, CancellationToken cancellationToken = default)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        return await context.Files
            .FirstOrDefaultAsync(f => f.UserId == userId && f.Id == fileId, cancellationToken);
    }

    // The file and its bytes, or null in the same cases as GetAsync. Ownership
    // is checked before storage is touched at all.
    public async Task<OpenedFile?> OpenAsync(int userId, Guid fileId, CancellationToken cancellationToken = default)
    {
        var file = await GetAsync(userId, fileId, cancellationToken);
        if (file is null)
            return null;

        var content = await storage.OpenReadAsync(file.StorageKey, cancellationToken);
        if (content is null)
        {
            // Shouldn't happen: the row is only written after the bytes are
            // stored. To the user it looks like the file doesn't exist; the log
            // says what is really wrong.
            logger.LogError(
                "File {FileId} of user {UserId} has no bytes in storage under {StorageKey}.",
                file.Id, userId, file.StorageKey);
            return null;
        }
        return new OpenedFile(file, content);
    }

    public async Task<StorageUsage> GetUsageAsync(int userId)
    {
        await using var context = await factory.CreateDbContextAsync();
        return new StorageUsage(await UsedBytesAsync(context, userId), settings.UserQuotaBytes, settings.MaxFileBytes);
    }

    /// <summary>
    /// Stores an uploaded file and returns its row. folderId null = the top level.
    /// </summary>
    /// <param name="fileName">The name the client sent. Only its last path segment
    /// is used; if that is taken in the folder, a number is added before the
    /// extension ("photo 2.jpg") rather than failing.</param>
    /// <param name="statedLength">The size the client says the file is, if known.
    /// Only used to refuse early; the real size is counted while storing.</param>
    /// <remarks>
    /// What each failure leaves behind:
    /// <list type="bullet">
    /// <item>Bad folder, bad name, no room even before reading: nothing was stored.</item>
    /// <item>Too large, client disconnects, storage fails while copying: the copy
    /// stops and IFileStorage.SaveAsync promises nothing is kept under the key.</item>
    /// <item>Empty, over the quota once the real size is known, the database
    /// insert fails: the bytes were stored, so they are deleted again before the
    /// error goes on. If that delete fails too it is logged, and the bytes stay
    /// behind with no row pointing at them: unreachable, only wasted space.</item>
    /// <item>The app dies between storing and inserting: the same unreachable bytes
    /// (and for LocalFileStorage, perhaps a ".tmp" file). A later clean-up can find
    /// them by comparing storage with the table.</item>
    /// </list>
    /// No failure leaves a row without bytes, except the case the database can't
    /// rule out: the commit reaching the server but its reply getting lost. Then
    /// the bytes are deleted, and OpenAsync logs and reports the file missing.
    /// </remarks>
    public async Task<StoredFile> UploadAsync(
        int userId, int? folderId, string fileName, Stream content,
        long? statedLength = null, CancellationToken cancellationToken = default)
    {
        // 1. Everything that can be checked before reading a byte.
        var name = CleanUploadName(fileName);
        if (statedLength == 0)
            throw EmptyFile();
        if (statedLength > settings.MaxFileBytes)
            throw TooLarge();

        await using (var context = await factory.CreateDbContextAsync(cancellationToken))
        {
            await FolderService.RequireFolderAsync(context, userId, folderId);
            var used = await UsedBytesAsync(context, userId);
            if (used + Math.Max(statedLength ?? 0, 1) > settings.UserQuotaBytes)
                throw OverQuota(used);
        }

        // 2. The bytes. The id is chosen now because the storage key is made from it.
        var file = new StoredFile
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            FolderId = folderId,
            MimeType = FileTypes.FromName(name),
        };
        file.StorageKey = FileStorageKey.For(userId, file.Id);

        var counted = new SizeLimitedStream(content, settings.MaxFileBytes);
        try
        {
            await storage.SaveAsync(file.StorageKey, counted, cancellationToken);
        }
        catch (Exception) when (counted.LimitPassed)
        {
            // The stream stopped the copy (whatever the storage wrapped its
            // exception in), so this is the size limit, not a storage fault.
            throw TooLarge();
        }

        // 3. The row. The bytes exist from here on, so any failure deletes them.
        // This part doesn't take the cancellation token: it is quick, and a
        // client leaving now shouldn't stop it half way.
        try
        {
            if (counted.BytesRead == 0)
                throw EmptyFile();
            file.SizeBytes = counted.BytesRead;

            await using var context = await factory.CreateDbContextAsync();
            await using var transaction = await context.Database.BeginTransactionAsync();
            await LockUserFilesAsync(context, userId);

            // Now the real size is known, decide.
            var used = await UsedBytesAsync(context, userId);
            if (used + file.SizeBytes > settings.UserQuotaBytes)
                throw OverQuota(used);

            // The folder may have gone to the trash while the bytes were arriving.
            await FolderService.RequireFolderAsync(context, userId, folderId);

            var siblings = await SiblingNamesAsync(context, userId, folderId);
            file.Name = VaultName.UniqueFileName(name, siblings);
            file.CreatedAt = file.UpdatedAt = DateTime.UtcNow;
            context.Files.Add(file);
            await VaultDb.SaveAsync(context, TakenMessage(file.Name));
            await transaction.CommitAsync();
            return file;
        }
        catch
        {
            await DeleteBytesAfterFailedUploadAsync(file.StorageKey);
            throw;
        }
    }

    // Keeps whatever extension the user types, or none: renaming "photo.jpg"
    // to "photo.png" is allowed and changes only the name. How the file is
    // served (its MIME type) was decided at upload and stays.
    public async Task<bool> RenameAsync(int userId, Guid fileId, string name)
    {
        await using var context = await factory.CreateDbContextAsync();
        var file = await context.Files.FirstOrDefaultAsync(f => f.UserId == userId && f.Id == fileId);
        if (file is null)
            return false;

        var finalName = VaultName.Clean(name, "file");
        if (finalName == file.Name)
            return true;

        var siblings = await SiblingNamesAsync(context, userId, file.FolderId, exceptId: file.Id);
        if (VaultName.IsTaken(finalName, siblings))
            throw new VaultRuleException(TakenMessage(finalName));

        file.Name = finalName;
        file.UpdatedAt = DateTime.UtcNow;
        await VaultDb.SaveAsync(context, TakenMessage(finalName));
        return true;
    }

    // newFolderId null = move to the top level. Only the row changes; the bytes
    // stay where they are, because the storage key doesn't mention the folder.
    public async Task<bool> MoveAsync(int userId, Guid fileId, int? newFolderId)
    {
        await using var context = await factory.CreateDbContextAsync();
        var file = await context.Files.FirstOrDefaultAsync(f => f.UserId == userId && f.Id == fileId);
        if (file is null)
            return false;
        if (file.FolderId == newFolderId)
            return true;

        await FolderService.RequireFolderAsync(context, userId, newFolderId);

        var siblings = await SiblingNamesAsync(context, userId, newFolderId);
        if (VaultName.IsTaken(file.Name, siblings))
            throw new VaultRuleException(TakenMessage(file.Name));

        file.FolderId = newFolderId;
        file.UpdatedAt = DateTime.UtcNow;
        await VaultDb.SaveAsync(context, TakenMessage(file.Name));
        return true;
    }

    // Soft delete, like notes. The bytes stay in storage, and keep counting
    // against the quota, so the trash can restore the file. Nothing purges
    // trashed files yet; a retention policy comes in a later phase.
    public async Task<bool> TrashAsync(int userId, Guid fileId)
    {
        await using var context = await factory.CreateDbContextAsync();
        var now = DateTime.UtcNow;
        var changed = await context.Files
            .Where(f => f.UserId == userId && f.Id == fileId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(f => f.DeletedAt, now)
                .SetProperty(f => f.UpdatedAt, now));
        return changed > 0;
    }

    // "25 MB", "1 GB", "980.5 MB", "512 KB", "300 bytes". For messages, and for
    // screens showing sizes and usage.
    public static string FormatSize(long bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0
            ? (bytes == 1 ? "1 byte" : $"{bytes} bytes")
            : $"{value.ToString("0.#", CultureInfo.InvariantCulture)} {units[unit]}";
    }

    // Everything the user has stored, trashed files included: those still take
    // up space until they are purged.
    private static Task<long> UsedBytesAsync(AppDbContext context, int userId) =>
        context.Files.IgnoreQueryFilters()
            .Where(f => f.UserId == userId)
            .SumAsync(f => f.SizeBytes);

    // Holds a lock named after the user until the transaction ends, so only one
    // upload per user at a time can be deciding. Without it, two uploads
    // finishing at the same moment could each see room for themselves and
    // together pass the quota, or both pick the free name "photo 2.jpg".
    // sp_getapplock is SQL Server's way to lock a name rather than a row.
    private static async Task LockUserFilesAsync(AppDbContext context, int userId)
    {
        var resource = $"aether-files-{userId}";
        await context.Database.ExecuteSqlAsync($"""
            DECLARE @result int;
            EXEC @result = sp_getapplock @Resource = {resource}, @LockMode = 'Exclusive',
                @LockOwner = 'Transaction', @LockTimeout = 30000;
            IF @result < 0 RAISERROR('Timed out waiting for another upload of this user to finish.', 16, 1);
            """);
    }

    // Browsers and phones sometimes send a whole path ("C:\Users\me\photo.jpg");
    // only the last part is the name. A name too long to keep is shortened,
    // keeping its extension, rather than refused; it leaves room for a " 99"
    // to be added when the name is taken.
    private static string CleanUploadName(string? fileName)
    {
        var name = (fileName ?? "").Split('/', '\\')[^1].Trim();

        var longest = VaultName.MaxLength - 4;
        if (name.Length > longest)
        {
            var (stem, extension) = VaultName.SplitExtension(name);
            var room = longest - extension.Length;
            if (room > 0)
                name = stem[..room].TrimEnd() + extension;
        }

        return VaultName.Clean(name, "file");
    }

    private async Task DeleteBytesAfterFailedUploadAsync(string key)
    {
        try
        {
            await storage.DeleteAsync(key);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Could not delete {StorageKey} after a failed upload. The bytes are left in storage with no file pointing at them.",
                key);
        }
    }

    private VaultRuleException TooLarge() =>
        new($"This file is larger than the {FormatSize(settings.MaxFileBytes)} limit.");

    private VaultRuleException OverQuota(long used) =>
        new($"There isn't room for this file: you've used {FormatSize(used)} of your {FormatSize(settings.UserQuotaBytes)}.");

    private static VaultRuleException EmptyFile() => new("This file is empty.");

    private static string TakenMessage(string name) =>
        $"There is already a file named “{name}” here.";

    private static async Task<List<string>> SiblingNamesAsync(
        AppDbContext context, int userId, int? folderId, Guid? exceptId = null)
    {
        return await context.Files
            .Where(f => f.UserId == userId && f.FolderId == folderId && f.Id != exceptId)
            .Select(f => f.Name)
            .ToListAsync();
    }
}

// Reads through to another stream, counting the bytes, and refuses to go on
// once more than `limit` have passed. This is how an upload's real size is
// known without trusting anything the client says, and how a too-big upload
// is stopped part way instead of being stored in full first.
internal sealed class SizeLimitedStream(Stream inner, long limit) : Stream
{
    public long BytesRead { get; private set; }

    // True once the limit was passed and reading was refused.
    public bool LimitPassed { get; private set; }

    public override int Read(byte[] buffer, int offset, int count) =>
        Count(inner.Read(buffer, offset, count));

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        Count(await inner.ReadAsync(buffer, cancellationToken));

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    private int Count(int read)
    {
        BytesRead += read;
        if (BytesRead > limit)
        {
            LimitPassed = true;
            throw new InvalidDataException($"The upload is larger than {limit} bytes.");
        }
        return read;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
