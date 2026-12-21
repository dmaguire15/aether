using Aether.Models;
using Aether.Services;

namespace Aether.Api;

// Copies database rows and service results into the API's own records
// (ApiContracts.cs). One place, so every endpoint sends a note, a folder or a
// time the same way.
internal static class ApiMapping
{
    public static FolderResponse ToResponse(this Folder folder) =>
        new(folder.Id, folder.ParentId, folder.Name);

    public static NoteSummaryResponse ToResponse(this NoteSummary note) =>
        new(note.Id, note.FolderId, note.Title);

    public static NoteSummaryResponse ToSummaryResponse(this Note note) =>
        new(note.Id, note.FolderId, note.Title);

    public static NoteResponse ToResponse(this Note note) =>
        new(note.Id, note.FolderId, note.Title, note.Content, ApiRowVersion.Encode(note.RowVersion),
            ApiTime.Utc(note.CreatedAt), ApiTime.Utc(note.UpdatedAt));

    public static NoteSavedResponse ToSavedResponse(this Note note) =>
        new(note.Id, ApiRowVersion.Encode(note.RowVersion), ApiTime.Utc(note.UpdatedAt));

    public static TrashItemResponse ToResponse(this TrashItem item) =>
        item.Kind == TrashKind.File
            ? new(item.Kind, null, item.FileId, item.Name, ApiTime.Utc(item.DeletedAt))
            : new(item.Kind, item.Id, null, item.Name, ApiTime.Utc(item.DeletedAt));
}

internal static class ApiTime
{
    // The database keeps UTC times without saying so (DateTimeKind.Unspecified),
    // which would go out as "2026-12-20T10:15:30.1234567" with no zone: a
    // phone would read that as its own local time. Marking it UTC adds the "Z".
    //
    // The fraction of a second is dropped because Swift's standard decoder
    // (JSONDecoder's .iso8601) refuses times that have one. Nothing an app
    // shows or decides needs it; conflicts are caught by rowVersion, not times.
    public static DateTime Utc(DateTime stored) =>
        new(stored.Ticks - stored.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
}

internal static class ApiRowVersion
{
    // SQL Server's rowversion is 8 bytes. In JSON it travels as base64 text
    // ("AAAAAAAAB9E="), which the app keeps and sends back unchanged.
    private const int Length = 8;

    public static string Encode(byte[] rowVersion) => Convert.ToBase64String(rowVersion);

    // False when the text isn't something this server could have sent.
    public static bool TryDecode(string? text, out byte[] rowVersion)
    {
        rowVersion = [];
        if (string.IsNullOrEmpty(text))
            return false;

        var buffer = new byte[Length];
        if (!Convert.TryFromBase64String(text, buffer, out var written) || written != Length)
            return false;

        rowVersion = buffer;
        return true;
    }
}
