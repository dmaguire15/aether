using System.Globalization;
using System.Security.Claims;
using System.Text.Json.Serialization;
using Aether.Models;
using Aether.Services;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Microsoft.OpenApi;

namespace Aether.Api;

// The answer to an upload, whatever happened. Each file is tried on its own,
// so one that is refused doesn't stop the others:
//   201 Created     at least one file was stored: { "created": [...], "failed": [...] }
//   400 Bad Request nothing was stored: the same, plus "error", a message for
//                   the user (the first failure's, or what was wrong with the
//                   request as a whole: no file, too many files, a bad folderId).
public sealed record UploadResponse(
    IReadOnlyList<FileSummary> Created,
    IReadOnlyList<UploadFailure> Failed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null);

// Name: the file name exactly as the client sent it, so it can match it up.
public sealed record UploadFailure(string Name, string Error);

/// <summary>
/// The HTTP endpoints for files, under /api/v1/files. Used by the web app's own
/// pages (with the login cookie) and by the apps (with a bearer token); they go
/// through FileService, so the same rules apply to both.
/// </summary>
public static class FileEndpoints
{
    private static readonly ApiError NotFoundError = new("That file doesn't exist.");

    // The most files one upload request may carry.
    public const int MaxFilesPerRequest = 10;

    // Sent with every file, as a second line of defence behind the
    // inline/attachment choice. If a file were ever shown as a page anyway,
    // sandbox treats it as coming from a site of its own, with script, forms
    // and plugins off, and default-src 'none' stops it loading anything. The
    // allowances are what the browser's own viewers need: inline styles (how
    // Chrome centres an image on a dark background), and the image or video
    // itself.
    private const string FilePolicy =
        "sandbox; default-src 'none'; style-src 'unsafe-inline'; img-src 'self' data:; media-src 'self'";

    // The same for PDFs, minus sandbox: Chrome's PDF viewer needs script and
    // plugins, which sandbox turns off, and shows a blank page instead (other
    // sites hit this too: Jira, Redmine). object-src 'self' lets the viewer
    // embed the PDF it was opened for. Anything a PDF's own script does runs
    // inside the viewer, not in a page of our site.
    private const string PdfPolicy =
        "default-src 'none'; style-src 'unsafe-inline'; img-src 'self' data:; object-src 'self'";

    public static RouteGroupBuilder MapFileEndpoints(this RouteGroupBuilder api)
    {
        var settings = ((IEndpointRouteBuilder)api).ServiceProvider.GetRequiredService<IOptions<StorageOptions>>().Value;

        // The biggest upload request we accept: the most files, each at the
        // limit, plus a megabyte for the form's own text. The server's defaults
        // (about 28 MB for a request, 128 MB for one part of a form) would cut
        // uploads off with an error before FileService could give its message,
        // or below Storage:MaxFileBytes if that were raised; these replace them
        // for this endpoint only.
        var requestLimit = settings.MaxFileBytes * MaxFilesPerRequest + 1024 * 1024;

        // Signing in, the anti-forgery rule and the error answers come from the
        // /api/v1 group these are mapped on (ApiEndpoints.cs).
        var files = api.MapGroup("/files").WithTags("Files");

        files.MapGet("", ListAsync)
            .WithName("ListFiles")
            .WithSummary("Every live file, by name.");

        files.MapGet("/usage", UsageAsync)
            .WithName("GetStorageUsage")
            .WithSummary("How much is stored, the quota, and the largest file allowed (all in bytes).");

        files.MapGet("/{id:guid}", DownloadAsync)
            .WithName("DownloadFile")
            .WithSummary("The file's bytes.")
            .WithDescription(
                "Served with the type decided at upload. Supports Range requests (206) and If-None-Match (304; the "
                + "ETag never changes, because a file's bytes never do). ?download=1 asks for a download rather than "
                + "showing it in a browser tab.")
            .Produces(StatusCodes.Status200OK, typeof(Stream), "application/octet-stream")
            .Produces(StatusCodes.Status206PartialContent, typeof(Stream), "application/octet-stream")
            .Produces(StatusCodes.Status304NotModified)
            .Produces<ApiError>(StatusCodes.Status404NotFound);

        // The anti-forgery check for uploads is the API's own (ApiAntiforgery.cs),
        // like every other change. The framework would otherwise check a form
        // post by itself, before the endpoint filters, and refuse the phone
        // app's uploads, which come with a bearer token and no anti-forgery
        // token; DisableAntiforgery turns that automatic check off.
        files.MapPost("", UploadAsync)
            .WithName("UploadFiles")
            .WithSummary("Upload one or more files (multipart/form-data).")
            .WithDescription(
                $"Parts named \"file\" (up to {MaxFilesPerRequest}), and optionally a field \"folderId\" (missing or "
                + "empty = the top level). Each file succeeds or fails on its own: 201 when at least one was stored, "
                + "400 when none was; both list created and failed files. A name that is taken gets a number "
                + "(\"photo 2.jpg\"). The type is decided from the name's extension, never from the request.")
            .DisableAntiforgery()
            .WithMetadata(new RequestSizeLimitAttribute(requestLimit))
            .WithFormOptions(multipartBodyLengthLimit: requestLimit)
            .Produces<UploadResponse>(StatusCodes.Status201Created)
            .Produces<UploadResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiError>(StatusCodes.Status413PayloadTooLarge)
            .AddOpenApiOperationTransformer(DescribeUploadForm);

        files.MapPatch("/{id:guid}", UpdateAsync)
            .WithName("UpdateFile")
            .WithSummary("Rename and/or move a file.")
            .WithDescription(
                "{ \"name\": \"Receipt.pdf\" } renames (any extension; how the file is served doesn't change); "
                + "{ \"move\": { \"folderId\": 7 } } moves it into folder 7; { \"move\": {} } to the top level. "
                + "Both at once is fine; on a 400 nothing changed.");

        files.MapDelete("/{id:guid}", TrashAsync)
            .WithName("TrashFile")
            .WithSummary("Move a file to the trash. It keeps counting against the quota until it is purged.");

        return api;
    }

    // GET /api/v1/files: every live file of the user, as FileSummary JSON, by name.
    private static async Task<Ok<List<FileSummary>>> ListAsync(ClaimsPrincipal user, FileService files) =>
        TypedResults.Ok(await files.GetSummariesAsync(user.GetUserId()));

    // GET /api/v1/files/usage: { usedBytes, quotaBytes, maxFileBytes }.
    private static async Task<Ok<StorageUsage>> UsageAsync(ClaimsPrincipal user, FileService files) =>
        TypedResults.Ok(await files.GetUsageAsync(user.GetUserId()));

    // POST /api/v1/files, multipart/form-data: one or more parts named "file",
    // and optionally a field "folderId" (missing or empty = the top level).
    //
    // The framework reads the whole form before this runs. It keeps each file
    // in memory only up to 64 KB and spills the rest to a temporary file on
    // disk, so a big upload never sits in memory whole.
    private static async Task<IResult> UploadAsync(
        IFormCollection form, ClaimsPrincipal user, FileService files, VaultEvents events,
        CancellationToken cancellationToken)
    {
        var userId = user.GetUserId();
        var parts = form.Files.GetFiles("file");
        if (parts.Count == 0)
            return RequestError("Choose a file to upload.");
        if (parts.Count > MaxFilesPerRequest)
            return RequestError($"Send at most {MaxFilesPerRequest} files at a time.");

        int? folderId = null;
        var folderField = form["folderId"].ToString();
        if (folderField.Length > 0)
        {
            if (!int.TryParse(folderField, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
                return RequestError("That folder doesn't exist any more.");
            folderId = parsed;
        }

        var created = new List<FileSummary>();
        var failed = new List<UploadFailure>();
        foreach (var part in parts)
        {
            try
            {
                await using var content = part.OpenReadStream();
                // part.Length is what the server received for this part. It only
                // lets FileService refuse early; it counts the bytes itself.
                var file = await files.UploadAsync(userId, folderId, part.FileName, content, part.Length, cancellationToken);
                created.Add(FileSummary.From(file));
            }
            catch (VaultRuleException ex)
            {
                failed.Add(new UploadFailure(part.FileName, ex.Message));
            }
        }

        if (created.Count == 0)
            return TypedResults.Json(new UploadResponse(created, failed, failed[0].Error), statusCode: StatusCodes.Status400BadRequest);

        events.NotifyChanged(userId);
        return TypedResults.Json(new UploadResponse(created, failed), statusCode: StatusCodes.Status201Created);
    }

    // PATCH /api/v1/files/{id} { name?, move? }
    private static async Task<Results<Ok<FileSummary>, NotFound<ApiError>, BadRequest<ApiError>>> UpdateAsync(
        Guid id, UpdateFileRequest request, ClaimsPrincipal user, FileService files, VaultEvents events)
    {
        var userId = user.GetUserId();
        var file = await files.GetAsync(userId, id);
        if (file is null)
            return TypedResults.NotFound(NotFoundError);
        if (request.Name is null && request.Move is null)
            return TypedResults.BadRequest(new ApiError("Send a new name, a move, or both."));

        var found = await RenameAndMove.ApplyAsync(
            file.Name, request.Name, request.Move,
            name => files.RenameAsync(userId, id, name),
            folderId => files.MoveAsync(userId, id, folderId));
        var updated = found ? await files.GetAsync(userId, id) : null;
        if (updated is null)
            return TypedResults.NotFound(NotFoundError);

        events.NotifyChanged(userId);
        return TypedResults.Ok(FileSummary.From(updated));
    }

    // DELETE /api/v1/files/{id}: to the trash. Restore it with POST /api/v1/trash/restore.
    private static async Task<Results<NoContent, NotFound<ApiError>>> TrashAsync(
        Guid id, ClaimsPrincipal user, FileService files, VaultEvents events)
    {
        var userId = user.GetUserId();
        if (!await files.TrashAsync(userId, id))
            return TypedResults.NotFound(NotFoundError);

        events.NotifyChanged(userId);
        return TypedResults.NoContent();
    }

    // The upload handler reads the form as a whole (IFormCollection), so the
    // framework can't tell the OpenAPI document which fields it expects. This
    // spells them out, so a generated client gets a proper upload method.
    private static Task DescribeUploadForm(
        OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        operation.RequestBody = new OpenApiRequestBody
        {
            Required = true,
            Content = new Dictionary<string, OpenApiMediaType>
            {
                ["multipart/form-data"] = new()
                {
                    Schema = new OpenApiSchema
                    {
                        Type = JsonSchemaType.Object,
                        Required = new HashSet<string> { "file" },
                        Properties = new Dictionary<string, IOpenApiSchema>
                        {
                            ["file"] = new OpenApiSchema
                            {
                                Type = JsonSchemaType.Array,
                                Items = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" },
                                Description = $"The files, each as a part named \"file\" (at most {MaxFilesPerRequest}).",
                            },
                            ["folderId"] = new OpenApiSchema
                            {
                                Type = JsonSchemaType.String,
                                Description = "The id of the folder to put them in. Missing or empty = the top level.",
                            },
                        },
                    },
                },
            },
        };
        return Task.CompletedTask;
    }

    // GET /api/v1/files/{id}: the file's bytes. 404 when the file isn't this
    // user's, is in the trash, or never existed: the same answer for all three,
    // so nobody can learn which ids exist. ?download=1 always downloads.
    //
    // Range requests work (a PDF or a video can jump to the middle), and so do
    // conditional ones: the ETag is the file's id, because a file's bytes never
    // change (a new upload is a new file with a new id).
    private static async Task<IResult> DownloadAsync(
        Guid id, string? download, ClaimsPrincipal user, FileService files, HttpContext http,
        CancellationToken cancellationToken)
    {
        var opened = await files.OpenAsync(user.GetUserId(), id, cancellationToken);
        if (opened is null)
            return TypedResults.NotFound(NotFoundError);

        var file = opened.File;
        var forceDownload = download is "1" or "true";
        var inline = !forceDownload && FileTypes.CanShowInline(file.MimeType);

        var headers = http.Response.Headers;

        // Never guess the type from the bytes: an "image" whose bytes look like
        // HTML must not be shown as HTML.
        headers.XContentTypeOptions = "nosniff";
        headers.ContentSecurityPolicy = FileTypes.IsPdf(file.MimeType) ? PdfPolicy : FilePolicy;

        // private: only the user's own browser may keep a copy, never a shared
        // cache. no-cache: it must check with us before each use. That check is
        // a request carrying the login cookie, so the ownership check runs
        // every time (the next person on a shared computer can't open a
        // copy kept from someone else's session), and when nothing changed the
        // answer is a 304 with no body.
        headers.CacheControl = "private, no-cache";

        // Other sites' pages can't embed our files, even by guessing a URL.
        headers["Cross-Origin-Resource-Policy"] = "same-origin";

        // inline = show it in the tab; attachment = download it. SetHttpFileName
        // writes the name twice: an ASCII-only filename= for old clients, and
        // filename*=UTF-8''... carrying the real name, accents, emoji and all.
        var disposition = new ContentDispositionHeaderValue(inline ? "inline" : "attachment");
        disposition.SetHttpFileName(file.Name);
        headers.ContentDisposition = disposition.ToString();

        // The database keeps UTC times without saying so; say so.
        var lastModified = new DateTimeOffset(DateTime.SpecifyKind(file.CreatedAt, DateTimeKind.Utc));

        // Stream (not Bytes): the file is copied to the response a piece at a
        // time, and the stream is disposed when the response is done.
        return TypedResults.Stream(
            opened.Content, file.MimeType,
            lastModified: lastModified,
            entityTag: new EntityTagHeaderValue($"\"{file.Id:N}\""),
            enableRangeProcessing: true);
    }

    private static JsonHttpResult<UploadResponse> RequestError(string message) =>
        TypedResults.Json(new UploadResponse([], [], message), statusCode: StatusCodes.Status400BadRequest);
}
