namespace Aether.Services;

// The "Storage" section of appsettings.json. The defaults here are the same as
// the ones written there, so a missing section still gives sensible limits.
public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    // Where the bytes of uploads go: "Local" (a folder on this machine, for
    // development) or "AzureBlob" (production). See FileStorageSetup.
    public string Provider { get; set; } = "Local";

    // For Local: the folder, relative to the app's content root unless absolute.
    public string LocalPath { get; set; } = "App_Data/files";

    // The largest single upload. 25 MB.
    public long MaxFileBytes { get; set; } = 25L * 1024 * 1024;

    // The most one user may store in all, trashed files included. 1 GB.
    public long UserQuotaBytes { get; set; } = 1024L * 1024 * 1024;

    public AzureStorageOptions Azure { get; set; } = new();
}

public sealed class AzureStorageOptions
{
    // A secret: keep it out of appsettings.json. Set it as the environment
    // variable Storage__Azure__ConnectionString, or in user secrets.
    public string? ConnectionString { get; set; }

    // Created on first use if it doesn't exist, with no public access.
    public string Container { get; set; } = "files";
}
