using Aether.Services;

namespace Aether.Components.Vault;

// How a file is shown: its icon's name (in the tree, on its page and in the trash),
// the words for its type, and which viewer its page uses. All decided from the
// MIME type, which the server chose from the name at upload (FileTypes) and
// which a rename doesn't change.
public static class FileDisplay
{
    public enum Viewer { Image, Pdf, Audio, Video, None }

    // The file's own page in the app (FilePage.razor). Not to be confused with
    // MarkdownRenderer.FileUrl, the address of its bytes.
    public static string PageUrl(Guid fileId) => $"/file/{fileId:D}";

    // The name of the file's icon, for <Icon Name="..." /> (Icon.razor).
    public static string Icon(string mimeType) => ViewerFor(mimeType) switch
    {
        Viewer.Image => "image",
        Viewer.Pdf => "pdf",
        Viewer.Audio => "audio",
        Viewer.Video => "video",
        // An SVG or a HEIC photo is still a picture, even though it can't be
        // shown in the page.
        _ when mimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) => "image",
        _ => "file",
    };

    // What the file page shows the file with. Only types the download
    // endpoint itself would show in the browser (FileTypes.CanShowInline) get
    // a viewer; anything it sends as a download (HTML, SVG and the like, which
    // could run script on our site) is never shown in the page either.
    public static Viewer ViewerFor(string mimeType)
    {
        if (!FileTypes.CanShowInline(mimeType))
            return Viewer.None;
        if (FileTypes.IsRasterImage(mimeType))
            return Viewer.Image;
        if (FileTypes.IsPdf(mimeType))
            return Viewer.Pdf;
        if (mimeType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
            return Viewer.Audio;
        if (mimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
            return Viewer.Video;
        return Viewer.None;
    }

    // "PNG image", "PDF document", "MP3 audio"... and the MIME type itself for
    // anything not listed.
    public static string Kind(string mimeType) => mimeType.ToLowerInvariant() switch
    {
        "application/pdf" => "PDF document",
        "image/png" => "PNG image",
        "image/jpeg" => "JPEG image",
        "image/gif" => "GIF image",
        "image/webp" => "WebP image",
        "image/avif" => "AVIF image",
        "image/bmp" => "BMP image",
        "image/svg+xml" => "SVG image",
        "image/heic" or "image/heif" => "HEIC photo",
        "audio/mpeg" => "MP3 audio",
        "audio/wav" or "audio/x-wav" => "WAV audio",
        "audio/mp4" => "M4A audio",
        "audio/ogg" => "Ogg audio",
        "video/mp4" => "MP4 video",
        "video/webm" => "WebM video",
        "video/quicktime" => "QuickTime video",
        "application/zip" or "application/x-zip-compressed" => "ZIP archive",
        "text/plain" => "Text file",
        "text/csv" => "CSV file",
        "text/html" => "HTML page",
        "application/json" => "JSON file",
        "application/msword"
            or "application/vnd.openxmlformats-officedocument.wordprocessingml.document" => "Word document",
        "application/vnd.ms-excel"
            or "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" => "Excel spreadsheet",
        "application/vnd.ms-powerpoint"
            or "application/vnd.openxmlformats-officedocument.presentationml.presentation" => "PowerPoint presentation",
        FileTypes.Unknown => "File",
        _ => mimeType,
    };
}
