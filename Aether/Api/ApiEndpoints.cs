using Aether.Services;
using Microsoft.AspNetCore.Mvc;

namespace Aether.Api;

/// <summary>
/// Maps the whole public API, /api/v1. Each area's endpoints are in a file of
/// their own (AuthEndpoints.cs, NoteEndpoints.cs...); this file sets up what
/// they all share.
/// </summary>
/// <remarks>
/// Every endpoint stays thin: it reads the request, calls the same service
/// method the website's pages call (so the same rules apply to both), and turns
/// the answer into a status code and a small JSON record. The services take the
/// signed-in user's id first and filter by it, so asking for someone else's
/// note finds nothing, and the endpoint answers 404, exactly as for a note that
/// never existed: nobody can learn which ids are someone else's.
///
/// After a change succeeds, the endpoint tells VaultEvents, so that the user's
/// open browser tabs reload what they show.
/// </remarks>
public static class ApiEndpoints
{
    public const string Prefix = "/api/v1";

    // The largest JSON body any endpoint here accepts (uploads have their own
    // limit). The biggest real one is a note's text: NoteService.MaxContentLength
    // characters, each of which can take up to 6 bytes in JSON ("\u00e9"), plus
    // room for the rest of the request. Anything bigger is refused with 413
    // before it is read into memory. (The server's default is about 28 MB.)
    public const long MaxJsonRequestBytes = NoteService.MaxContentLength * 6L + 64 * 1024;

    public static IEndpointRouteBuilder MapApiEndpoints(this IEndpointRouteBuilder app)
    {
        // Sign-in: open to anyone, rate limited. A group of its own, outside the
        // one below, so none of the rules for signed-in requests apply to it.
        app.MapAuthEndpoints();

        // A route group: every endpoint mapped on `api` gets the URL prefix and
        // everything chained on here, without repeating it.
        var api = app.MapGroup(Prefix)
            // Signed in by the login cookie or a bearer token (ApiSetup.cs);
            // otherwise 401.
            .RequireAuthorization(ApiSetup.PolicyName)
            // Endpoint filters run around every endpoint in the group, in this
            // order. First: a change let in by the cookie needs an anti-forgery
            // token (ApiAntiforgery.cs).
            .AddEndpointFilter(ApiAntiforgery.RequireForCookieSignInAsync)
            // Then: a broken vault rule becomes 400 with the service's message.
            .AddEndpointFilter(ApiErrors.VaultRulesAsBadRequestAsync)
            .WithMetadata(new RequestSizeLimitAttribute(MaxJsonRequestBytes))
            // For the OpenAPI document: any of these can answer 401.
            .WithMetadata(new ProducesResponseTypeMetadata(StatusCodes.Status401Unauthorized, typeof(ApiError), ["application/json"]));

        api.MapVaultEndpoints();
        api.MapFolderEndpoints();
        api.MapNoteEndpoints();
        api.MapFileEndpoints();
        api.MapTrashEndpoints();

        return app;
    }
}

// A PATCH can rename and move in one request. The services do one at a time,
// so this does the rename first: that way, moving "Plan" into a folder that
// already has a "Plan" works when the same request renames it to something
// free. If the move is then refused, the old name is put back, so that an
// error means nothing changed. (Putting it back can only fail if something
// took the old name in the moment between; the 400 still goes out.)
internal static class RenameAndMove
{
    // False when the item turned out not to exist (the endpoint answers 404).
    // A broken rule throws VaultRuleException, as the services do.
    public static async Task<bool> ApplyAsync(
        string currentName, string? newName, MoveTarget? move,
        Func<string, Task<bool>> rename, Func<int?, Task<bool>> moveTo)
    {
        var renamed = false;
        if (newName is not null)
        {
            if (!await rename(newName))
                return false;
            renamed = true;
        }

        if (move is not null)
        {
            try
            {
                if (!await moveTo(move.FolderId))
                    return false;
            }
            catch (VaultRuleException) when (renamed)
            {
                try
                {
                    await rename(currentName);
                }
                catch (VaultRuleException)
                {
                    // The old name was taken meanwhile; the new one stays.
                }
                throw;
            }
        }

        return true;
    }
}
