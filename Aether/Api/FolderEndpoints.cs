using System.Security.Claims;
using Aether.Services;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Aether.Api;

/// <summary>
/// Folders: /api/v1/folders. To list them, use GET /api/v1/tree.
/// </summary>
public static class FolderEndpoints
{
    private static readonly ApiError NotFoundError = new("That folder doesn't exist.");

    public static RouteGroupBuilder MapFolderEndpoints(this RouteGroupBuilder api)
    {
        var folders = api.MapGroup("/folders").WithTags("Folders");

        folders.MapPost("", CreateAsync)
            .WithName("CreateFolder")
            .WithSummary("Create a folder.")
            .WithDescription(
                "Without a name it is called \"New folder\" (or \"New folder 2\"...). Without a parentId it goes "
                + "at the top level. 400 when the name is taken or not allowed, or the parent folder doesn't exist.");

        folders.MapPatch("/{id:int}", UpdateAsync)
            .WithName("UpdateFolder")
            .WithSummary("Rename and/or move a folder.")
            .WithDescription(
                "{ \"name\": \"Recipes\" } renames; { \"move\": { \"folderId\": 7 } } moves it into folder 7; "
                + "{ \"move\": {} } moves it to the top level. Both at once is fine; on a 400 nothing changed.");

        folders.MapDelete("/{id:int}", TrashAsync)
            .WithName("TrashFolder")
            .WithSummary("Move a folder to the trash, with everything inside it.");

        return api;
    }

    // POST /api/v1/folders { name?, parentId? } (send {} for a "New folder" at the top level)
    private static async Task<Results<Created<FolderResponse>, BadRequest<ApiError>>> CreateAsync(
        CreateFolderRequest request, ClaimsPrincipal user, FolderService folders, VaultEvents events)
    {
        var userId = user.GetUserId();
        var folder = await folders.CreateAsync(userId, request.ParentId, request.Name);

        events.NotifyChanged(userId);
        // No Location header: a folder has no URL of its own to fetch.
        return TypedResults.Created((string?)null, folder.ToResponse());
    }

    // PATCH /api/v1/folders/{id} { name?, move? }
    private static async Task<Results<Ok<FolderResponse>, NotFound<ApiError>, BadRequest<ApiError>>> UpdateAsync(
        int id, UpdateFolderRequest request, ClaimsPrincipal user, FolderService folders, VaultEvents events)
    {
        var userId = user.GetUserId();
        var folder = await folders.GetFolderAsync(userId, id);
        if (folder is null)
            return TypedResults.NotFound(NotFoundError);
        if (request.Name is null && request.Move is null)
            return TypedResults.BadRequest(new ApiError("Send a new name, a move, or both."));

        var found = await RenameAndMove.ApplyAsync(
            folder.Name, request.Name, request.Move,
            name => folders.RenameAsync(userId, id, name),
            parentId => folders.MoveAsync(userId, id, parentId));
        var updated = found ? await folders.GetFolderAsync(userId, id) : null;
        if (updated is null)
            return TypedResults.NotFound(NotFoundError);

        events.NotifyChanged(userId);
        return TypedResults.Ok(updated.ToResponse());
    }

    // DELETE /api/v1/folders/{id}: to the trash, with its contents. Restore it
    // with POST /api/v1/trash/restore.
    private static async Task<Results<NoContent, NotFound<ApiError>>> TrashAsync(
        int id, ClaimsPrincipal user, FolderService folders, VaultEvents events)
    {
        var userId = user.GetUserId();
        if (!await folders.TrashAsync(userId, id))
            return TypedResults.NotFound(NotFoundError);

        events.NotifyChanged(userId);
        return TypedResults.NoContent();
    }
}
