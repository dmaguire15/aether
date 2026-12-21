using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Aether.Api;

/// <summary>
/// The services behind /api/v1, registered from Program.cs with one call:
/// sign-in by bearer token for apps, the authorization policy every endpoint
/// uses, the rate limit on the sign-in endpoints, the JSON settings, and the
/// OpenAPI document.
/// </summary>
public static class ApiSetup
{
    // The authorization policy on every /api/v1 endpoint except sign-in.
    public const string PolicyName = "Api";

    // The rate limit policy on the sign-in endpoints.
    public const string SignInRateLimit = "sign-in";

    public static IServiceCollection AddAetherApi(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ApiOptions>(configuration.GetSection(ApiOptions.SectionName));

        // ----- Sign-in for apps: bearer tokens -----
        //
        // The website signs in with a cookie, which a browser keeps and sends by
        // itself. An app instead holds two tokens and sends the first in a
        // header with every request: "Authorization: Bearer <access token>".
        // These are Identity's own tokens: the user's claims (their id, among
        // others) encrypted with the server's data-protection keys, so the
        // server can read them back without storing anything. When the access
        // token runs out, the refresh token buys a new pair (AuthEndpoints.cs).
        //
        // AddIdentity (Program.cs) already set up the cookie; this adds the
        // bearer scheme next to it. The lifetimes come from the "Api" section.
        services.AddAuthentication().AddBearerToken(IdentityConstants.BearerScheme);
        services.AddOptions<BearerTokenOptions>(IdentityConstants.BearerScheme)
            .Configure<IOptions<ApiOptions>>((bearer, api) =>
            {
                bearer.BearerTokenExpiration = TimeSpan.FromMinutes(api.Value.AccessTokenMinutes);
                bearer.RefreshTokenExpiration = TimeSpan.FromDays(api.Value.RefreshTokenDays);
            });

        // ----- Who may call the API -----
        //
        // One policy naming both ways in: a request is let in if either the
        // login cookie (the website) or a bearer token (an app) vouches for it.
        // Without either, the answer is 401. ApiAntiforgery.cs reads this list
        // to decide which requests need an anti-forgery token.
        services.AddAuthorizationBuilder()
            .AddPolicy(PolicyName, policy => policy
                .AddAuthenticationSchemes(IdentityConstants.ApplicationScheme, IdentityConstants.BearerScheme)
                .RequireAuthenticatedUser());

        // ----- Rate limit on sign-in -----
        //
        // Counts sign-in and refresh requests per network address in a fixed
        // window (Api:AuthRateLimit); past the limit the answer is 429 until
        // the window ends. Slows down anyone trying passwords from one place.
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(SignInRateLimit, context =>
            {
                var limit = context.RequestServices.GetRequiredService<IOptions<ApiOptions>>().Value.AuthRateLimit;
                var address = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                return RateLimitPartition.GetFixedWindowLimiter(address, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = limit.PermitLimit,
                    Window = TimeSpan.FromSeconds(limit.WindowSeconds),
                    QueueLimit = 0,
                });
            });
            options.OnRejected = async (context, cancellationToken) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter =
                        ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }
                await context.HttpContext.Response.WriteAsJsonAsync(
                    new ApiError("Too many sign-in attempts from here. Wait a minute and try again."), cancellationToken);
            };
        });

        // ----- JSON -----
        //
        // The settings for every JSON body the endpoints read or write. Names
        // are camelCase already (the framework's default for the web).
        services.ConfigureHttpJsonOptions(options =>
        {
            var json = options.SerializerOptions;

            // Enums as words ("note"), not numbers (1): clearer, and safe if the
            // enum's order ever changes. Numbers are refused when reading.
            json.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));

            // Numbers as numbers only. The framework's default also accepts
            // "12" in quotes, which makes the OpenAPI document describe every
            // number as "a number or a string", and generated clients clumsy.
            json.NumberHandling = JsonNumberHandling.Strict;

            // Hold requests to the records in ApiContracts.cs: a property
            // without "?" must be present and not null, or the request is
            // refused with 400 before the endpoint runs. Without these, a
            // missing "content" would arrive as null in a string that says it
            // can't be null. They also make the OpenAPI document mark those
            // properties as required and non-null.
            json.RespectNullableAnnotations = true;
            json.RespectRequiredConstructorParameters = true;
        });

        // ----- OpenAPI -----
        services.AddOpenApi(ApiDocument.Configure);

        return services;
    }
}
