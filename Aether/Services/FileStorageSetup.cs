namespace Aether.Services;

public static class FileStorageSetup
{
    // Builds the IFileStorage that Storage:Provider asks for. Called once at
    // start-up; a setting that can't work stops the app there, with a message
    // saying which setting to fix, instead of failing at the first upload.
    public static IFileStorage Create(StorageOptions options, string contentRootPath)
    {
        if (string.Equals(options.Provider, "Local", StringComparison.OrdinalIgnoreCase))
        {
            // Path.Combine keeps LocalPath as it is when it's already absolute.
            return new LocalFileStorage(Path.Combine(contentRootPath, options.LocalPath));
        }

        if (string.Equals(options.Provider, "AzureBlob", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(options.Azure.ConnectionString))
            {
                throw new InvalidOperationException(
                    "Storage:Provider is \"AzureBlob\", but Storage:Azure:ConnectionString is not set. "
                    + "Set it (for example as the environment variable Storage__Azure__ConnectionString).");
            }
            return new AzureBlobFileStorage(options.Azure.ConnectionString, options.Azure.Container);
        }

        throw new InvalidOperationException(
            $"Storage:Provider is \"{options.Provider}\". It must be \"Local\" or \"AzureBlob\".");
    }
}
