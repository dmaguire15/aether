using Aether.Services;

namespace Aether.Api;

/// <summary>
/// Makes every error answer from /api look the same: the right status code and
/// a body of <c>{ "error": "message for the user" }</c>, so an app needs one
/// piece of code to show any failure.
/// </summary>
/// <remarks>
/// The endpoints write that body themselves for the errors they know about (a
/// note that doesn't exist, a broken rule). This catches the rest, which the
/// framework answers with a bare status code and no body: not signed in (401),
/// a request it couldn't read (400, 413, 415), a URL or method that doesn't
/// exist (404, 405). It also turns a crash into a 500 with the same shape,
/// instead of the website's HTML error page.
/// </remarks>
public static class ApiErrors
{
    // Runs only for requests under /api; the website's pages are left alone.
    // Goes early in Program.cs, so it is wrapped around everything that can
    // answer an API call: rate limiting, sign-in checks and the endpoints.
    public static IApplicationBuilder UseApiErrors(this IApplicationBuilder app) =>
        app.UseWhen(
            context => context.Request.Path.StartsWithSegments("/api"),
            api => api.Use(HandleAsync));

    private static async Task HandleAsync(HttpContext context, RequestDelegate next)
    {
        try
        {
            await next(context);
        }
        catch (BadHttpRequestException ex) when (!context.Response.HasStarted)
        {
            // The framework couldn't read the request (bad JSON, a body over the
            // size limit...). In Development it throws instead of just setting
            // the status code; treat both the same.
            context.Response.Clear();
            context.Response.StatusCode = ex.StatusCode;
        }
        catch (Exception ex) when (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
        {
            context.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger(typeof(ApiErrors))
                .LogError(ex, "Unhandled error in {Method} {Path}", context.Request.Method, context.Request.Path);
            context.Response.Clear();
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        }

        // An error status with nothing written yet: add the message.
        var response = context.Response;
        if (response.StatusCode >= 400 && !response.HasStarted
            && response.ContentType is null && response.ContentLength is null)
        {
            await response.WriteAsJsonAsync(new ApiError(MessageFor(response.StatusCode)));
        }
    }

    private static string MessageFor(int status) => status switch
    {
        StatusCodes.Status400BadRequest => "The request couldn't be read. Check that it is JSON with the fields this endpoint expects.",
        StatusCodes.Status401Unauthorized => "You need to sign in.",
        StatusCodes.Status403Forbidden => "You can't do that.",
        StatusCodes.Status404NotFound => "Not found.",
        StatusCodes.Status405MethodNotAllowed => "That method isn't allowed here.",
        StatusCodes.Status413PayloadTooLarge => "The request is too large.",
        StatusCodes.Status415UnsupportedMediaType => "The request's content type isn't supported here. Send JSON (or a form, for uploads).",
        StatusCodes.Status429TooManyRequests => "Too many requests. Wait a minute and try again.",
        >= 500 => "Something went wrong on the server. Try again in a moment.",
        _ => "The request couldn't be handled.",
    };

    /// <summary>
    /// An endpoint filter for the whole API: when a service refuses a change
    /// because it breaks one of the vault's rules (a name that's taken, a
    /// folder moved into itself...), the answer is 400 with the service's own
    /// message, which is written to be shown to the user. Endpoints can then
    /// just call the service, as the web pages do, without a try/catch each.
    /// </summary>
    public static async ValueTask<object?> VaultRulesAsBadRequestAsync(
        EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (VaultRuleException ex)
        {
            return TypedResults.BadRequest(new ApiError(ex.Message));
        }
    }
}
