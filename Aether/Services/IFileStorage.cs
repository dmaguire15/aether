using System.Text.RegularExpressions;

namespace Aether.Services;

/// <summary>
/// Somewhere to keep the bytes of uploaded files. The database holds only a
/// file's details and its key; this holds the bytes under that key. Development
/// uses a local folder (LocalFileStorage), production Azure Blob Storage
/// (AzureBlobFileStorage).
/// </summary>
/// <remarks>
/// Keys come from <see cref="FileStorageKey.For"/>, and both implementations
/// refuse anything else. Nothing here knows about users or ownership: FileService
/// checks that before it ever asks for a key.
/// </remarks>
public interface IFileStorage
{
    // Stores everything `content` gives until it ends. All or nothing: if this
    // throws (the client went away, the stream refused to go on, the disk is
    // full), nothing is left under the key. A key is written once; saving to a
    // key that already holds something fails rather than overwrite it.
    Task SaveAsync(string key, Stream content, CancellationToken cancellationToken = default);

    // The bytes, or null when nothing is stored under the key. The caller
    // disposes the stream. It can seek and knows its length, which is what lets
    // a download answer range requests (a PDF or a video jumping to the middle).
    Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default);

    // Removes the bytes. No error when there is nothing there.
    Task DeleteAsync(string key, CancellationToken cancellationToken = default);
}

public static partial class FileStorageKey
{
    // "{userId}/{fileId}", e.g. "12/3f2a9c4e-0b1d-4e5f-8a7b-6c5d4e3f2a1b". Only
    // the user and the file's random id: no folder, no name, so renames and
    // moves never touch storage, and one key can't be worked out from another.
    public static string For(int userId, Guid fileId) => $"{userId}/{fileId:D}";

    // Exactly the shape For produces and nothing else: no "..", no drive letters,
    // no leading slash, no backslashes. The storage classes check every key with
    // this, so a bug elsewhere can't turn into reading or writing any other file.
    public static bool IsValid(string? key) => key is not null && Shape().IsMatch(key);

    internal static void Require(string? key)
    {
        if (!IsValid(key))
            throw new ArgumentException($"\"{key}\" is not a valid storage key.", nameof(key));
    }

    // \z rather than $: $ also matches before a final newline.
    [GeneratedRegex(@"^[0-9]{1,10}/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\z")]
    private static partial Regex Shape();
}
