using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;

namespace Aether.Api;

/// <summary>
/// The API's one rule against cross-site request forgery, as an endpoint
/// filter on every /api/v1 endpoint (sign-in excepted).
/// </summary>
/// <remarks>
/// <para>The danger: a browser sends our login cookie with every request to our
/// site, even one started by another site's page (a hidden form that posts to
/// /api/v1/notes/5, say). The cookie alone can't prove the request came from
/// one of our own pages. An anti-forgery token can: our pages get one, other
/// sites can't read it. So a request that changes something and was let in by
/// the cookie must carry the token, in the RequestVerificationToken header (or,
/// for an upload form, the __RequestVerificationToken field).</para>
///
/// <para>A request let in by a bearer token needs none. A browser never attaches
/// a bearer token by itself; only code that holds the token (our phone app) can
/// send one, so the token already proves who sent the request.</para>
///
/// <para>How the filter tells the two apart matters. It doesn't look at which
/// headers are present: a forged request could carry the cookie (sent by the
/// browser) and a made-up "Authorization: Bearer x" header. It asks each way of
/// signing in that the API accepts whether it vouches for this request. If any
/// of them other than the bearer token does (the login cookie, in practice),
/// the token is required, whatever else the request carries. So the only
/// requests that skip the check are ones that nothing but a valid bearer token
/// let in.</para>
///
/// <para>Reading (GET, HEAD) changes nothing and needs no token.</para>
/// </remarks>
public static class ApiAntiforgery
{
    public static async ValueTask<object?> RequireForCookieSignInAsync(
        EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;

        // A status of 400 or more already means the framework couldn't read the
        // request; the endpoint won't run, so there is nothing to protect, and
        // its own status (413, say) should stand.
        if (IsReadOnly(http.Request.Method) || http.Response.StatusCode >= 400)
            return await next(context);

        if (await SignedInOtherThanByBearerTokenAsync(http)
            && !await http.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(http))
        {
            return TypedResults.BadRequest(new ApiError(
                "This request is missing its security token. Reload the page and try again."));
        }

        return await next(context);
    }

    private static bool IsReadOnly(string method) =>
        HttpMethods.IsGet(method) || HttpMethods.IsHead(method)
        || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method);

    // True when any way of signing in that the API accepts, other than the
    // bearer token, vouches for this request. The list comes from the API's
    // authorization policy (ApiSetup.cs), so a way added there later is covered
    // here without anyone remembering to: it needs the token until it is
    // deliberately exempted. (The tests add their stand-in for the cookie to
    // that policy, and so it needs the token too.)
    //
    // Asking a scheme again is cheap: each one remembers its answer for the
    // rest of the request.
    private static async Task<bool> SignedInOtherThanByBearerTokenAsync(HttpContext http)
    {
        var policy = await http.RequestServices.GetRequiredService<IAuthorizationPolicyProvider>()
            .GetPolicyAsync(ApiSetup.PolicyName)
            ?? throw new InvalidOperationException($"The {ApiSetup.PolicyName} authorization policy is missing.");

        // A policy naming no schemes would mean the default one, the cookie,
        // let the request in. Fail safe: require the token.
        if (policy.AuthenticationSchemes.Count == 0)
            return true;

        foreach (var scheme in policy.AuthenticationSchemes)
        {
            if (scheme == IdentityConstants.BearerScheme)
                continue;
            if ((await http.AuthenticateAsync(scheme)).Succeeded)
                return true;
        }
        return false;
    }
}
