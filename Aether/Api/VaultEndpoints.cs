using System.Globalization;
using System.Security.Claims;
using Aether.Models;
using Aether.Services;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;

namespace Aether.Api;

/// <summary>
/// Read-only views across the whole vault: who is signed in, the folder tree,
/// search, tags and the graph. None of them change anything.
/// </summary>
public static class VaultEndpoints
{
    public static RouteGroupBuilder MapVaultEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/me", GetMeAsync)
            .WithName("GetMe")
            .WithTags("Account")
            .WithSummary("Who is signed in.");

        api.MapGet("/tree", GetTreeAsync)
            .WithName("GetTree")
            .WithTags("Vault")
            .WithSummary("Every live folder, note and file, without note text.")
            .WithDescription(
                "Build the folder tree from parentId (folders) and folderId (notes, files); null means the top level. "
                + "Open a note with GET /api/v1/notes/{id}; a file's bytes are at GET /api/v1/files/{id}.");

        api.MapGet("/search", SearchAsync)
            .WithName("Search")
            .WithTags("Vault")
            .WithSummary("Notes whose title or text contains every word of q.")
            .WithDescription(
                $"Ignores case. Notes matching in the title come first. limit: 1 to {SearchService.MaxResults}, "
                + "default 50. An empty q finds nothing.");

        api.MapGet("/tags", GetTagsAsync)
            .WithName("ListTags")
            .WithTags("Vault")
            .WithSummary("Every #tag in the vault, with how many notes carry it.");

        // {*tag}: the rest of the path, slashes included, so a nested tag
        // reads naturally: /api/v1/tags/project/alpha.
        api.MapGet("/tags/{*tag}", GetTaggedNotesAsync)
            .WithName("ListNotesWithTag")
            .WithTags("Vault")
            .WithSummary("The notes carrying a tag, or a tag nested under it.")
            .WithDescription("\"project\" also finds notes tagged #project/alpha. With or without the '#', any case.");

        api.MapGet("/graph", GetGraphAsync)
            .WithName("GetGraph")
            .WithTags("Vault")
            .WithSummary("Every note, and every [[link]] between two notes.");

        return api;
    }

    // GET /api/v1/me
    //   401 also when the account was deleted while its token still works
    private static async Task<Results<Ok<MeResponse>, JsonHttpResult<ApiError>>> GetMeAsync(
        ClaimsPrincipal user, UserManager<AppUser> users)
    {
        var account = await users.FindByIdAsync(user.GetUserId().ToString(CultureInfo.InvariantCulture));
        return account is null
            ? TypedResults.Json(new ApiError("This account no longer exists."), statusCode: StatusCodes.Status401Unauthorized)
            : TypedResults.Ok(new MeResponse(account.Id, account.Email ?? ""));
    }

    // GET /api/v1/tree
    private static async Task<Ok<TreeResponse>> GetTreeAsync(
        ClaimsPrincipal user, FolderService folders, NoteService notes, FileService files)
    {
        var userId = user.GetUserId();
        var folderList = await folders.GetFoldersAsync(userId);
        var noteList = await notes.GetSummariesAsync(userId);
        var fileList = await files.GetSummariesAsync(userId);

        return TypedResults.Ok(new TreeResponse(
            folderList.Select(f => f.ToResponse()).ToList(),
            noteList.Select(n => n.ToResponse()).ToList(),
            fileList));
    }

    // GET /api/v1/search?q=...&limit=...
    private static async Task<Results<Ok<List<SearchHitResponse>>, BadRequest<ApiError>>> SearchAsync(
        string? q, int? limit, ClaimsPrincipal user, SearchService search)
    {
        var max = limit ?? 50;
        if (max is < 1 or > SearchService.MaxResults)
            return TypedResults.BadRequest(new ApiError($"limit must be between 1 and {SearchService.MaxResults}."));

        var hits = await search.SearchAsync(user.GetUserId(), q, max);
        return TypedResults.Ok(hits.Select(h => new SearchHitResponse(h.NoteId, h.FolderId, h.Title, h.Snippet)).ToList());
    }

    // GET /api/v1/tags
    private static async Task<Ok<List<TagResponse>>> GetTagsAsync(ClaimsPrincipal user, TagService tags)
    {
        var all = await tags.GetTagsAsync(user.GetUserId());
        return TypedResults.Ok(all.Select(t => new TagResponse(t.Tag, t.Count)).ToList());
    }

    // GET /api/v1/tags/{tag}: an empty list for a tag nobody uses (a tag
    // isn't a thing that exists on its own, so there is no 404).
    private static async Task<Ok<List<NoteSummaryResponse>>> GetTaggedNotesAsync(
        string? tag, ClaimsPrincipal user, TagService tags)
    {
        var notes = await tags.GetNotesAsync(user.GetUserId(), tag ?? "");
        return TypedResults.Ok(notes.Select(n => n.ToResponse()).ToList());
    }

    // GET /api/v1/graph
    private static async Task<Ok<GraphResponse>> GetGraphAsync(ClaimsPrincipal user, LinkService links)
    {
        var graph = await links.GetGraphAsync(user.GetUserId());
        return TypedResults.Ok(new GraphResponse(
            graph.Nodes.Select(n => new GraphNodeResponse(n.Id, n.Title, n.FolderId)).ToList(),
            graph.Edges.Select(e => new GraphEdgeResponse(e.SourceId, e.TargetId)).ToList()));
    }
}
