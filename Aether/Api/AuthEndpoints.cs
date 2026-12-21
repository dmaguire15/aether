using Aether.Models;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Aether.Api;

/// <summary>
/// Sign-in for apps: /api/v1/auth/login and /api/v1/auth/refresh. Modelled on
/// what Identity's own MapIdentityApi does for these two, written out here
/// because MapIdentityApi would also open endpoints we don't want, sign-up
/// among them (sign-up stays closed; see Registration:Open).
/// </summary>
/// <remarks>
/// The website doesn't use these: it signs in on its sign-in page and keeps a
/// cookie. An app signs in once with the email and password and gets two
/// tokens: an access token, sent with every request, which works for an hour,
/// and a refresh token, which buys a new pair when the access token runs out
/// and works for 30 days (both set in the "Api" section). The app stores them
/// (in the iPhone's Keychain), never the password.
/// </remarks>
public static class AuthEndpoints
{
    // The same answer for every failed sign-in: an unknown email, a wrong
    // password, or an account locked after too many wrong ones. Saying which
    // would tell a stranger whether an email has an account here.
    private const string SignInFailed =
        "That email and password don't match an account. After several wrong tries, sign-in pauses for a few minutes.";

    private const string SignInExpired = "Your sign-in has expired. Sign in again.";

    // A password hash that matches nothing, made on first use. See LoginAsync.
    private static string? decoyHash;

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup($"{ApiEndpoints.Prefix}/auth")
            .AllowAnonymous()
            .RequireRateLimiting(ApiSetup.SignInRateLimit)
            .WithTags("Sign-in");

        // Both take JSON, which a page on another site can't send to us with a
        // plain form, and answer with tokens in the body rather than a cookie,
        // which such a page couldn't read anyway. So no anti-forgery token.
        auth.MapPost("/login", LoginAsync)
            .WithName("Login")
            .WithSummary("Sign in with email and password; get an access token and a refresh token.")
            .WithDescription(
                "Wrong email, wrong password and a locked account all get the same 401. After 5 wrong passwords "
                + "the account is locked for 5 minutes.")
            .Produces<ApiError>(StatusCodes.Status400BadRequest)
            .Produces<ApiError>(StatusCodes.Status401Unauthorized)
            .Produces<ApiError>(StatusCodes.Status429TooManyRequests);

        auth.MapPost("/refresh", RefreshAsync)
            .WithName("Refresh")
            .WithSummary("Swap a refresh token for a new access token and refresh token.")
            .WithDescription(
                "401 when the refresh token has expired, the account no longer exists, or the password has been "
                + "changed since the token was issued: the app should then ask the user to sign in again.")
            .Produces<ApiError>(StatusCodes.Status400BadRequest)
            .Produces<ApiError>(StatusCodes.Status401Unauthorized)
            .Produces<ApiError>(StatusCodes.Status429TooManyRequests);

        return app;
    }

    // POST /api/v1/auth/login { email, password }
    //   200 { tokenType: "Bearer", accessToken, expiresIn (seconds), refreshToken }
    //   401 { error } for anything that isn't a successful sign-in
    private static async Task<Results<Ok<AccessTokenResponse>, EmptyHttpResult, JsonHttpResult<ApiError>>> LoginAsync(
        LoginRequest request, SignInManager<AppUser> signIn, UserManager<AppUser> users)
    {
        var user = string.IsNullOrWhiteSpace(request.Email) ? null : await users.FindByEmailAsync(request.Email.Trim());
        if (user is null)
        {
            // Checking a real password takes a noticeable fraction of a second
            // (the hash is slow on purpose). Answering an unknown email at once
            // would let anyone time the reply to find out which emails have
            // accounts, so check the password against a decoy hash first.
            decoyHash ??= users.PasswordHasher.HashPassword(new AppUser(), Guid.NewGuid().ToString());
            users.PasswordHasher.VerifyHashedPassword(new AppUser(), decoyHash, request.Password);
            return Failed(SignInFailed);
        }

        // SignInManager normally signs in with the cookie. Pointed at the bearer
        // scheme instead, a successful sign-in writes the token answer (200,
        // { accessToken, refreshToken, ... }) to the response itself, which is
        // why this endpoint then returns nothing of its own.
        //
        // lockoutOnFailure counts wrong passwords; after 5 the account is locked
        // for 5 minutes (Identity's defaults, shared with the sign-in page).
        signIn.AuthenticationScheme = IdentityConstants.BearerScheme;
        var result = await signIn.PasswordSignInAsync(user, request.Password, isPersistent: false, lockoutOnFailure: true);

        // RequiresTwoFactor can't happen yet (nobody can turn two-factor
        // sign-in on), and is refused the same way if it ever does.
        return result.Succeeded ? TypedResults.Empty : Failed(SignInFailed);
    }

    // POST /api/v1/auth/refresh { refreshToken }
    //   200 a new pair, as from login
    //   401 { error } when the refresh token can't be used any more
    private static async Task<Results<Ok<AccessTokenResponse>, SignInHttpResult, JsonHttpResult<ApiError>>> RefreshAsync(
        RefreshRequest request, SignInManager<AppUser> signIn,
        [FromServices] IOptionsMonitor<BearerTokenOptions> bearerOptions, [FromServices] TimeProvider time)
    {
        // The refresh token is the user's claims, encrypted by this server
        // (with a different purpose from access tokens, so neither works as the
        // other). Unprotect decrypts it; null means it isn't one of ours.
        var protector = bearerOptions.Get(IdentityConstants.BearerScheme).RefreshTokenProtector;
        var ticket = protector.Unprotect(request.RefreshToken);

        // ValidateSecurityStampAsync looks the user up again and compares the
        // security stamp in the token with the one in the database. Identity
        // changes the stamp when the password changes, so that is what cuts off
        // every refresh token issued before (and a deleted user is gone too).
        if (ticket?.Properties.ExpiresUtc is not { } expires
            || time.GetUtcNow() >= expires
            || await signIn.ValidateSecurityStampAsync(ticket.Principal) is not { } user)
        {
            return Failed(SignInExpired);
        }

        // A fresh principal, so the new tokens carry the user's current claims.
        var principal = await signIn.CreateUserPrincipalAsync(user);
        return TypedResults.SignIn(principal, authenticationScheme: IdentityConstants.BearerScheme);
    }

    private static JsonHttpResult<ApiError> Failed(string message) =>
        TypedResults.Json(new ApiError(message), statusCode: StatusCodes.Status401Unauthorized);
}
