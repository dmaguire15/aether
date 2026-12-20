namespace Aether.Models;

// A file's details without anything internal (no storage key): what the
// sidebar lists, what the API returns as JSON, and what the markdown preview
// needs to embed it. Its bytes are at MarkdownRenderer.FileUrl(Id).
public sealed record FileSummary(Guid Id, int? FolderId, string Name, string MimeType, long SizeBytes)
{
    public static FileSummary From(StoredFile file) =>
        new(file.Id, file.FolderId, file.Name, file.MimeType, file.SizeBytes);
}
