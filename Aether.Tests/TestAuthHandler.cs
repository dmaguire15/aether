using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Aether.Tests;

// TEST ONLY. Signs a request in as whichever user id its X-Test-User header
// names, so endpoint tests don't have to go through the sign-in page and its
// cookie. Requests without the header are not signed in. The real app never
// registers this; only AetherApp does.
public sealed class TestAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Test";
    public const string UserHeader = "X-Test-User";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!int.TryParse(Request.Headers[UserHeader], out var userId))
            return Task.FromResult(AuthenticateResult.NoResult());

        var ticket = new AuthenticationTicket(CreatePrincipal(userId), SchemeName);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }

    // The signed-in user as the app sees it: the user id in the NameIdentifier
    // claim, as Identity's login cookie carries it. Anti-forgery tokens are tied
    // to this, so AetherApp makes its tokens for the same principal.
    public static ClaimsPrincipal CreatePrincipal(int userId) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], SchemeName));
}
