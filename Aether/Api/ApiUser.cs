using System.Security.Claims;

namespace Aether.Api;

public static class ApiUser
{
    // The signed-in user's id, from the NameIdentifier claim. Identity puts it
    // there for the login cookie, and its bearer tokens (next phase) carry the
    // same claim, so endpoints never care how the user signed in.
    //
    // Only called behind RequireAuthorization(), so a missing claim is a bug,
    // not a visitor who isn't signed in.
    public static int GetUserId(this ClaimsPrincipal user) =>
        int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
            ? userId
            : throw new InvalidOperationException("No user is signed in.");
}
