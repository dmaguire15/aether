namespace Aether.Services;

/// <summary>
/// Keeps uploads as ordinary files under one folder on this machine: the key
/// "12/3f2a..." becomes the file "{root}\12\3f2a...". For development; production
/// uses AzureBlobFileStorage.
/// </summary>
public sealed class LocalFileStorage : IFileStorage
{
    private readonly string root;

    // rootPath: the folder to keep everything in. Created by the first save.
    public LocalFileStorage(string rootPath)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
    }

    public async Task SaveAsync(string key, Stream content, CancellationToken cancellationToken = default)
    {
        var path = PathFor(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        // Write under a temporary name next to the real one, then rename it into
        // place. A rename within one folder is all or nothing, so the real name
        // only ever holds a complete file. If the app dies mid-copy, the
        // temporary file is left behind; it ends in ".tmp", which no key ever
        // does, so it is never served, only wastes the space.
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var file = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 81920, FileOptions.Asynchronous))
            {
                await content.CopyToAsync(file, cancellationToken);
            }

            // overwrite: false. Keys are new GUIDs, so one already being there
            // means a bug, and the existing bytes are someone's file.
            File.Move(temporary, path, overwrite: false);
        }
        catch
        {
            // Best effort: a failure to tidy up mustn't hide the real error.
            try { File.Delete(temporary); } catch (Exception) { }
            throw;
        }
    }

    public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default)
    {
        var path = PathFor(key);
        try
        {
            // FileShare.Delete: deleting the file while someone downloads it
            // shouldn't fail because of the download.
            Stream stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                bufferSize: 81920, FileOptions.Asynchronous);
            return Task.FromResult<Stream?>(stream);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return Task.FromResult<Stream?>(null);
        }
    }

    public Task DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        var path = PathFor(key);
        try
        {
            File.Delete(path); // no error when the file isn't there
        }
        catch (DirectoryNotFoundException)
        {
            // Nor when its folder isn't.
        }
        return Task.CompletedTask;
    }

    // The full path for a key, refusing anything that isn't a key of ours or
    // that would land outside the root. The shape check alone already rules out
    // "..", drive letters and leading slashes; the second check is there in case
    // that rule is ever loosened by mistake.
    private string PathFor(string key)
    {
        FileStorageKey.Require(key);

        var path = Path.GetFullPath(Path.Combine(root, key));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"\"{key}\" points outside the storage folder.", nameof(key));
        return path;
    }
}
