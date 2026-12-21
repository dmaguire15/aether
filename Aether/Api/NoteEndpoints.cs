using System.Security.Claims;
using Aether.Services;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Aether.Api;

/// <summary>
/// Notes: /api/v1/notes. To list them, use GET /api/v1/tree.
/// </summary>
/// <remarks>
/// Saving text is guarded by the note's rowVersion, as in the website's editor.
/// The app keeps the rowVersion that came with the text it is editing and sends
/// it back with the save. If the note has changed since (another device saved
/// first), the save is refused with 409 instead of silently overwriting that
/// device's work, and the answer carries the note as it is now.
/// </remarks>
public static class NoteEndpoints
{
    private static readonly ApiError NotFoundError = new("That note doesn't exist.");

    // The service's own words for the same rule (NoteService.SaveContentAsync).
    private const string TooLongMessage = "This note is too long to save.";

    public static RouteGroupBuilder MapNoteEndpoints(this RouteGroupBuilder api)
    {
        var notes = api.MapGroup("/notes").WithTags("Notes");

        notes.MapPost("", CreateAsync)
            .WithName("CreateNote")
            .WithSummary("Create a note, optionally with its first text.")
            .WithDescription(
                "Without a title it is called \"Untitled\" (or \"Untitled 2\"...). Without a folderId it goes at the "
                + "top level. 400 when the title is taken or not allowed, the folder doesn't exist, or the text is "
                + $"longer than {NoteService.MaxContentLength:N0} characters.")
            .Produces<ApiError>(StatusCodes.Status413PayloadTooLarge);

        notes.MapGet("/{id:int}", GetAsync)
            .WithName("GetNote")
            .WithSummary("A note with its text and rowVersion.");

        notes.MapPut("/{id:int}", SaveAsync)
            .WithName("SaveNote")
            .WithSummary("Save a note's text.")
            .WithDescription(
                "Send the whole text and the rowVersion that came with the text you started from. 200: saved; keep "
                + "the new rowVersion for the next save. 409: the note changed elsewhere first; the body's current "
                + "is the note as it is now. If current.content is the text you started from, only its title or "
                + "folder changed: save again with current.rowVersion. Otherwise ask the user: keep mine (save again "
                + $"with current.rowVersion) or take theirs. 400: longer than {NoteService.MaxContentLength:N0} "
                + "characters, or a rowVersion this server didn't send. 404: the note is in the trash or gone.")
            .Produces<ApiError>(StatusCodes.Status413PayloadTooLarge);

        notes.MapPatch("/{id:int}", UpdateAsync)
            .WithName("UpdateNote")
            .WithSummary("Rename and/or move a note.")
            .WithDescription(
                "{ \"title\": \"Shopping\" } renames; { \"move\": { \"folderId\": 7 } } moves it into folder 7; "
                + "{ \"move\": {} } moves it to the top level. Both at once is fine; on a 400 nothing changed. "
                + "This changes the note's rowVersion: fetch the note again before the next save, or handle the 409.");

        notes.MapDelete("/{id:int}", TrashAsync)
            .WithName("TrashNote")
            .WithSummary("Move a note to the trash.");

        notes.MapGet("/{id:int}/backlinks", GetBacklinksAsync)
            .WithName("GetBacklinks")
            .WithSummary("The notes whose text has a [[link]] to this note.");

        return api;
    }

    // POST /api/v1/notes { title?, folderId?, content? } (send {} for an "Untitled" note at the top level)
    private static async Task<Results<Created<NoteResponse>, BadRequest<ApiError>>> CreateAsync(
        CreateNoteRequest request, ClaimsPrincipal user, NoteService notes, VaultEvents events)
    {
        var userId = user.GetUserId();
        var content = request.Content ?? "";

        // Checked before the note exists, so a text that is too long doesn't
        // leave an empty note behind.
        if (content.Length > NoteService.MaxContentLength)
            return TypedResults.BadRequest(new ApiError(TooLongMessage));

        var note = await notes.CreateAsync(userId, request.FolderId, request.Title);
        if (content.Length > 0)
        {
            // The note was created a moment ago, so its rowVersion is current.
            // (If something did change it in between, the note still exists,
            // and the answer shows it as it is.)
            var saved = await notes.SaveContentAsync(userId, note.Id, content, note.RowVersion);
            note = saved.Note ?? note;
        }

        events.NotifyChanged(userId);
        return TypedResults.Created($"{ApiEndpoints.Prefix}/notes/{note.Id}", note.ToResponse());
    }

    // GET /api/v1/notes/{id}
    private static async Task<Results<Ok<NoteResponse>, NotFound<ApiError>>> GetAsync(
        int id, ClaimsPrincipal user, NoteService notes)
    {
        var note = await notes.GetNoteAsync(user.GetUserId(), id);
        return note is null ? TypedResults.NotFound(NotFoundError) : TypedResults.Ok(note.ToResponse());
    }

    // PUT /api/v1/notes/{id} { content, rowVersion }
    private static async Task<Results<Ok<NoteSavedResponse>, Conflict<NoteConflictResponse>, NotFound<ApiError>, BadRequest<ApiError>>> SaveAsync(
        int id, SaveNoteRequest request, ClaimsPrincipal user, NoteService notes, VaultEvents events)
    {
        if (!ApiRowVersion.TryDecode(request.RowVersion, out var rowVersion))
            return TypedResults.BadRequest(new ApiError("That rowVersion isn't one this server sent. Fetch the note again."));

        // Throws VaultRuleException ("too long to save") when the text is over
        // NoteService.MaxContentLength, which becomes 400.
        var userId = user.GetUserId();
        var result = await notes.SaveContentAsync(userId, id, request.Content, rowVersion);

        switch (result.Outcome)
        {
            case SaveOutcome.Saved:
                events.NotifyChanged(userId);
                return TypedResults.Ok(result.Note!.ToSavedResponse());

            case SaveOutcome.Gone:
                return TypedResults.NotFound(NotFoundError);

            default:
                var current = result.Note!;

                // Someone else saved first, but the note already holds exactly
                // this text (the same edit, sent twice): nothing to ask about.
                if (current.Content == request.Content)
                    return TypedResults.Ok(current.ToSavedResponse());

                return TypedResults.Conflict(new NoteConflictResponse(
                    "This note was changed somewhere else after you started editing.", current.ToResponse()));
        }
    }

    // PATCH /api/v1/notes/{id} { title?, move? }
    private static async Task<Results<Ok<NoteSummaryResponse>, NotFound<ApiError>, BadRequest<ApiError>>> UpdateAsync(
        int id, UpdateNoteRequest request, ClaimsPrincipal user, NoteService notes, VaultEvents events)
    {
        var userId = user.GetUserId();
        var note = await notes.GetNoteAsync(userId, id);
        if (note is null)
            return TypedResults.NotFound(NotFoundError);
        if (request.Title is null && request.Move is null)
            return TypedResults.BadRequest(new ApiError("Send a new title, a move, or both."));

        var found = await RenameAndMove.ApplyAsync(
            note.Title, request.Title, request.Move,
            title => notes.RenameAsync(userId, id, title),
            folderId => notes.MoveAsync(userId, id, folderId));
        var updated = found ? await notes.GetNoteAsync(userId, id) : null;
        if (updated is null)
            return TypedResults.NotFound(NotFoundError);

        events.NotifyChanged(userId);
        return TypedResults.Ok(updated.ToSummaryResponse());
    }

    // DELETE /api/v1/notes/{id}: to the trash. Restore it with POST /api/v1/trash/restore.
    private static async Task<Results<NoContent, NotFound<ApiError>>> TrashAsync(
        int id, ClaimsPrincipal user, NoteService notes, VaultEvents events)
    {
        var userId = user.GetUserId();
        if (!await notes.TrashAsync(userId, id))
            return TypedResults.NotFound(NotFoundError);

        events.NotifyChanged(userId);
        return TypedResults.NoContent();
    }

    // GET /api/v1/notes/{id}/backlinks
    private static async Task<Results<Ok<List<NoteSummaryResponse>>, NotFound<ApiError>>> GetBacklinksAsync(
        int id, ClaimsPrincipal user, NoteService notes, LinkService links)
    {
        var userId = user.GetUserId();
        if (await notes.GetNoteAsync(userId, id) is null)
            return TypedResults.NotFound(NotFoundError);

        var sources = await links.GetBacklinksAsync(userId, id);
        return TypedResults.Ok(sources.Select(n => n.ToResponse()).ToList());
    }
}
