using Azure;
using Azure.Storage;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace Aether.Services;

/// <summary>
/// Keeps uploads in Azure Blob Storage, one blob per file, named by its key
/// ("12/3f2a..."), all in one private container. For production; development
/// uses LocalFileStorage. Tested against Azurite, Microsoft's local emulator.
/// </summary>
public sealed class AzureBlobFileStorage : IFileStorage
{
    // Upload in pieces of this size. The SDK has to hold a piece in memory
    // before it sends it (it can't know how long an upload is until it ends),
    // so this caps the memory one upload uses. Without it the first piece is
    // 256 MB: a whole file would sit in memory.
    private const int PieceBytes = 4 * 1024 * 1024;

    private readonly BlobContainerClient container;

    // Set once the container is known to exist, so we ask Azure only once per
    // run of the app. Two requests racing to set it both just ask; harmless.
    private bool containerReady;

    public AzureBlobFileStorage(string connectionString, string containerName)
    {
        container = new BlobContainerClient(connectionString, containerName);
    }

    public async Task SaveAsync(string key, Stream content, CancellationToken cancellationToken = default)
    {
        var blob = await BlobAsync(key, cancellationToken);

        // A big upload goes up as separate blocks, and the blob only appears
        // when the last one is committed. If the stream fails half way, nothing
        // is committed: no blob exists under the key (Azure discards the loose
        // blocks by itself after a week). IfNoneMatch = All: fail rather than
        // overwrite, if the key somehow already holds a blob.
        await blob.UploadAsync(content, new BlobUploadOptions
        {
            Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All },
            TransferOptions = new StorageTransferOptions
            {
                InitialTransferSize = PieceBytes,
                MaximumTransferSize = PieceBytes,
            },
        }, cancellationToken);
    }

    public async Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default)
    {
        var blob = await BlobAsync(key, cancellationToken);
        try
        {
            // A stream that downloads as it is read, a piece at a time, and can
            // jump to any position (each jump is a ranged download).
            // allowModifications: false makes reading fail, rather than mix
            // old and new bytes, if the blob changed meanwhile (ours never do).
            return await blob.OpenReadAsync(new BlobOpenReadOptions(allowModifications: false), cancellationToken);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }
    }

    public async Task DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        var blob = await BlobAsync(key, cancellationToken);
        await blob.DeleteIfExistsAsync(DeleteSnapshotsOption.IncludeSnapshots, cancellationToken: cancellationToken);
    }

    private async Task<BlobClient> BlobAsync(string key, CancellationToken cancellationToken)
    {
        FileStorageKey.Require(key);

        if (!containerReady)
        {
            // PublicAccessType.None: no blob can be read without the account's
            // credentials. Every download goes through our own endpoint, which
            // checks who is asking.
            await container.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: cancellationToken);
            containerReady = true;
        }
        return container.GetBlobClient(key);
    }
}
