using System.Security.Claims;
using Aether.Services;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Aether.Api;

/// <summary>
/// The trash: /api/v1/trash. Things get here through DELETE on a folder, note
/// or file. Nothing is ever deleted for good yet.
/// </summary>
public static class TrashEndpoints
{
    public static RouteGroupBuilder MapTrashEndpoints(this RouteGroupBuilder api)
    {
        var trash = api.MapGroup("/trash").WithTags("Trash");

        trash.MapGet("", ListAsync)
            .WithName("ListTrash")
            .WithSummary("What is in the trash, most recently trashed first.")
            .WithDescription(
                "A trashed folder is listed once and stands for everything that went into the trash with it.");

        trash.MapPost("/restore", RestoreAsync)
            .WithName("RestoreFromTrash")
            .WithSummary("Take a folder, note or file out of the trash.")
            .WithDescription(
                "{ \"kind\": \"note\", \"id\": 12 }, { \"kind\": \"folder\", \"id\": 3 } or "
                + "{ \"kind\": \"file\", \"fileId\": \"…\" }. It goes back where it was; if that folder is gone, to "
                + "the top level, and if its name has been taken meanwhile, as \"Name (restored)\". A folder comes "
                + "back with everything that went in with it. Fetch the tree afterwards.");

        return api;
    }

    // GET /api/v1/trash
    private static async Task<Ok<List<TrashItemResponse>>> ListAsync(ClaimsPrincipal user, TrashService trash)
    {
        var items = await trash.GetItemsAsync(user.GetUserId());
        return TypedResults.Ok(items.Select(i => i.ToResponse()).ToList());
    }

    // POST /api/v1/trash/restore { kind, id?, fileId? }
    //   204 restored; 404 not in this user's trash (never trashed, already
    //   restored, or someone else's); 400 the id for that kind is missing
    private static async Task<Results<NoContent, NotFound<ApiError>, BadRequest<ApiError>>> RestoreAsync(
        RestoreRequest request, ClaimsPrincipal user, TrashService trash, VaultEvents events)
    {
        var userId = user.GetUserId();
        bool? restored = request switch
        {
            { Kind: TrashKind.Folder, Id: int folderId } => await trash.RestoreFolderAsync(userId, folderId),
            { Kind: TrashKind.Note, Id: int noteId } => await trash.RestoreNoteAsync(userId, noteId),
            { Kind: TrashKind.File, FileId: Guid fileId } => await trash.RestoreFileAsync(userId, fileId),
            _ => null,
        };

        if (restored is null)
            return TypedResults.BadRequest(new ApiError("Send an id for a folder or a note, or a fileId for a file."));
        if (restored is false)
            return TypedResults.NotFound(new ApiError("That isn't in the trash."));

        events.NotifyChanged(userId);
        return TypedResults.NoContent();
    }
}
