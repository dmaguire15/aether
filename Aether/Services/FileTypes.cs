using Microsoft.AspNetCore.StaticFiles;

namespace Aether.Services;

/// <summary>
/// What kind of file something is, and what that means for showing it. One
/// place, so the download endpoint and the markdown embeds make the same call.
/// </summary>
public static class FileTypes
{
    // For anything we don't recognise: "some bytes". Browsers download it.
    public const string Unknown = "application/octet-stream";

    // ASP.NET Core's table of ~400 extensions (the one static files use), plus
    // the photo format iPhones save in, which it doesn't know.
    private static readonly FileExtensionContentTypeProvider Provider = CreateProvider();

    // Shown with <img> when embedded in a note, and in the tab when opened.
    // Deliberately not image/svg+xml: an SVG is a document that can carry
    // script, not a picture made of pixels.
    private static readonly HashSet<string> RasterImages = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png", "image/jpeg", "image/gif", "image/webp", "image/avif", "image/bmp",
    };

    // The MIME type for a file name, from its extension: "photo.JPG" gives
    // "image/jpeg". Never from what a client claims: the client could say
    // "image/png" about an HTML page.
    public static string FromName(string fileName) =>
        Provider.TryGetContentType(fileName, out var type) ? type : Unknown;

    public static bool IsRasterImage(string mimeType) => RasterImages.Contains(mimeType);

    public static bool IsPdf(string mimeType) =>
        string.Equals(mimeType, "application/pdf", StringComparison.OrdinalIgnoreCase);

    // Whether a browser may show the file in the tab instead of downloading it.
    // Uploaded files are served from our own site, where the login cookie
    // lives, so anything a browser would treat as a page (HTML, SVG, XML,
    // JavaScript...) must never be shown there: it could run script as the
    // signed-in user. Only types that can't do that are on this list; all others
    // download.
    public static bool CanShowInline(string mimeType) =>
        IsRasterImage(mimeType)
        || IsPdf(mimeType)
        || string.Equals(mimeType, "text/plain", StringComparison.OrdinalIgnoreCase)
        || mimeType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)
        || mimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase);

    private static FileExtensionContentTypeProvider CreateProvider()
    {
        var provider = new FileExtensionContentTypeProvider();
        provider.Mappings[".heic"] = "image/heic";
        provider.Mappings[".heif"] = "image/heif";
        return provider;
    }
}
