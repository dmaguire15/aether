using Aether.Models;
using Aether.Services;

namespace Aether.Api;

// Everything the API sends and receives, apart from the upload answer (next to
// the upload endpoint in FileEndpoints.cs), FileSummary and StorageUsage (which
// the file endpoints already returned before this file existed).
//
// These are small records of their own rather than the database classes
// (Folder, Note...): the API is a promise to apps that may be months old, and
// a new column added for the website must not appear in it by accident. Each
// endpoint copies what it means to send into one of these.
//
// The JSON uses camelCase names ("folderId"). A property without "?" is always
// present and never null; one with "?" may be null. The server holds requests
// to that too (a request missing "content", say, is refused with 400; see the
// JSON settings in ApiSetup.cs), and the OpenAPI document says the same, so the
// Swift types come out right.
//
// Times are UTC, to the second: "2026-12-20T10:15:30Z" (see ApiTime).
// rowVersion is base64 text: hand it back unchanged, never decode it.

// The body of every error answer: a message that can be shown to the user as is.
public sealed record ApiError(string Error);

// ----- Signing in -----

public sealed record LoginRequest(string Email, string Password);

public sealed record RefreshRequest(string RefreshToken);

public sealed record MeResponse(int Id, string Email);

// ----- The vault as a whole -----

// Every live folder, note and file of the user, in name order, without note
// text. ParentId / FolderId null = at the top level.
public sealed record TreeResponse(
    IReadOnlyList<FolderResponse> Folders,
    IReadOnlyList<NoteSummaryResponse> Notes,
    IReadOnlyList<FileSummary> Files);

public sealed record FolderResponse(int Id, int? ParentId, string Name);

public sealed record NoteSummaryResponse(int Id, int? FolderId, string Title);

// ----- Folders, notes and files -----

// Name null = "New folder" (or "New folder 2"...). ParentId null = the top level.
public sealed record CreateFolderRequest(string? Name = null, int? ParentId = null);

// Title null = "Untitled" (or "Untitled 2"...). FolderId null = the top level.
// Content: the note's first text, if any.
public sealed record CreateNoteRequest(string? Title = null, int? FolderId = null, string? Content = null);

// A note with its text. RowVersion changes every time the note does (its text,
// title, folder, or a trip to the trash); send it back when saving.
public sealed record NoteResponse(
    int Id, int? FolderId, string Title, string Content, string RowVersion,
    DateTime CreatedAt, DateTime UpdatedAt);

// Content: the whole new text. RowVersion: the one that came with the text
// this edit started from.
public sealed record SaveNoteRequest(string Content, string RowVersion);

// The answer to a save that went through: keep this RowVersion for the next save.
public sealed record NoteSavedResponse(int Id, string RowVersion, DateTime UpdatedAt);

// The answer (409) to a save that lost a race: the note was changed somewhere
// else after the version the save was based on. Current is the note as it is
// now, so the app can offer "keep mine" (save again with Current.RowVersion)
// or "take theirs" (show Current.Content) without asking the server again.
public sealed record NoteConflictResponse(string Error, NoteResponse Current);

// For PATCH: where to move something. FolderId is the folder to put it in;
// null or missing = the top level.
//
// It is an object of its own, rather than a "folderId" field next to the new
// name, so that "move it to the top level" (folderId null) can be told apart
// from "don't move it": many JSON encoders, Swift's among them, leave out null
// fields altogether, which would make the two look the same.
public sealed record MoveTarget(int? FolderId = null);

// PATCH bodies: a new name, a move, or both. Missing = leave as it is.
public sealed record UpdateFolderRequest(string? Name = null, MoveTarget? Move = null);

public sealed record UpdateNoteRequest(string? Title = null, MoveTarget? Move = null);

public sealed record UpdateFileRequest(string? Name = null, MoveTarget? Move = null);

// ----- Search, tags, graph -----

// Snippet: about 160 characters of the note's text around the first match,
// with "…" where it was cut; empty when only the title matched.
public sealed record SearchHitResponse(int NoteId, int? FolderId, string Title, string Snippet);

// A tag (lower case, no '#', nested tags with '/') and how many live notes carry it.
public sealed record TagResponse(string Tag, int Count);

public sealed record GraphResponse(IReadOnlyList<GraphNodeResponse> Nodes, IReadOnlyList<GraphEdgeResponse> Edges);

public sealed record GraphNodeResponse(int Id, string Title, int? FolderId);

// SourceId's text has a [[link]] to TargetId.
public sealed record GraphEdgeResponse(int SourceId, int TargetId);

// ----- Trash -----

// One line in the trash. A folder stands for everything that went in with it.
// Folders and notes have number ids, files have GUIDs: for a folder or note,
// Id is set and FileId is null; for a file it is the other way round.
public sealed record TrashItemResponse(TrashKind Kind, int? Id, Guid? FileId, string Name, DateTime DeletedAt);

// What to take out of the trash: Kind, plus Id (folder, note) or FileId (file).
public sealed record RestoreRequest(TrashKind Kind, int? Id = null, Guid? FileId = null);
