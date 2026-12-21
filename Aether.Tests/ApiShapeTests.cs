using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Aether.Api;
using Aether.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;

namespace Aether.Tests;

// What every API answer has in common (the error body), and the OpenAPI
// document that describes the API to the Swift app's code generator.
[Collection(AppCollection.Name)]
public sealed class ApiShapeTests(AetherApp app)
{
    [Fact]
    public async Task Requests_the_framework_refuses_still_get_the_error_body()
    {
        var user = await app.Database.AddUserAsync();
        var client = app.CreateClientFor(user);

        await (await client.GetAsync("/api/v1/no-such-thing")).ErrorAsync(HttpStatusCode.NotFound);
        await (await client.GetAsync("/api/v1/notes/not-a-number")).ErrorAsync(HttpStatusCode.NotFound);
        await (await client.SendRawAsync(HttpMethod.Put, "/api/v1/tree", "{}")).ErrorAsync(HttpStatusCode.MethodNotAllowed);
        await (await client.SendRawAsync(HttpMethod.Post, "/api/v1/notes", "title=x", "text/plain")).ErrorAsync(HttpStatusCode.UnsupportedMediaType);
        await (await client.SendRawAsync(HttpMethod.Post, "/api/v1/notes", "{\"folderId\":\"12\"}")).ErrorAsync(HttpStatusCode.BadRequest);
        await (await client.SendRawAsync(HttpMethod.Post, "/api/v1/notes", "")).ErrorAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public void Json_endpoints_have_a_body_size_limit_and_uploads_a_bigger_one()
    {
        // The in-memory test server doesn't enforce these limits (Kestrel, the
        // real server, does, and answers 413), so this checks that each
        // endpoint carries the right one.
        var limits = app.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/v1/", StringComparison.Ordinal) == true
                && !e.RoutePattern.RawText.StartsWith("/api/v1/auth/", StringComparison.Ordinal))
            .ToDictionary(
                e => $"{e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Single()} {e.RoutePattern.RawText}",
                e => e.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize);

        var upload = limits["POST /api/v1/files/"];
        Assert.Equal(AetherApp.MaxFileBytes * FileEndpoints.MaxFilesPerRequest + 1024 * 1024, upload);
        Assert.All(limits.Where(l => l.Key != "POST /api/v1/files/"), l => Assert.Equal(ApiEndpoints.MaxJsonRequestBytes, l.Value));
        // Enough for a note at the limit, every character escaped.
        Assert.True(ApiEndpoints.MaxJsonRequestBytes > NoteService.MaxContentLength * @"\u00e9".Length);
    }

    [Fact]
    public async Task The_websites_own_pages_are_left_alone()
    {
        var response = await app.CreateClientFor(null).GetAsync("/Account/Login");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task The_openapi_document_is_only_served_in_development()
    {
        // These tests run as "Testing".
        var response = await app.CreateClientFor(null).GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task<OpenApiDocument> GetDocumentAsync() =>
        await app.Services.GetRequiredKeyedService<IOpenApiDocumentProvider>("v1").GetOpenApiDocumentAsync();

    [Fact]
    public async Task Every_api_endpoint_is_in_the_document_with_a_name_and_its_sign_in()
    {
        var document = await GetDocumentAsync();
        var endpoints = app.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/v1", StringComparison.Ordinal) == true)
            .SelectMany(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Select(m => (Method: m, e.RoutePattern.RawText)))
            .ToList();
        Assert.Equal(25, endpoints.Count);

        foreach (var (method, raw) in endpoints)
        {
            // The document writes {*tag} as {tag}, and drops route constraints
            // and the slash an empty route in a group ("") leaves at the end.
            var path = raw!.Replace("{*tag}", "{tag}").Replace(":int}", "}").Replace(":guid}", "}").TrimEnd('/');
            Assert.True(document.Paths.TryGetValue(path, out var item), $"{path} isn't in the document");
            var operation = item!.Operations![new HttpMethod(method)];
            Assert.False(string.IsNullOrEmpty(operation.OperationId), $"{method} {path} has no name");
            Assert.False(string.IsNullOrEmpty(operation.Summary), $"{method} {path} has no summary");

            var signIn = path.StartsWith("/api/v1/auth/", StringComparison.Ordinal);
            Assert.Equal(!signIn, operation.Security is { Count: > 0 });
            Assert.True(operation.Responses!.ContainsKey(signIn ? "429" : "401"), $"{method} {path} doesn't list its refusal");
        }

        Assert.Equal(["Bearer"], document.Components!.SecuritySchemes!.Keys);
        Assert.DoesNotContain(document.Paths.Keys, p => !p.StartsWith("/api/v1/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_saved_copy_in_docs_api_matches_what_the_app_serves()
    {
        // docs/api/openapi.json is what the Swift app's code is generated from.
        // When an endpoint changes, save a fresh copy from the running app
        // (/openapi/v1.json in Development); docs/api/README.md says how.
        var document = await GetDocumentAsync();
        var current = JsonNode.Parse(await document.SerializeAsJsonAsync(OpenApiSpecVersion.OpenApi3_1));
        var saved = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(RepositoryRoot(), "docs", "api", "openapi.json")));

        Assert.True(JsonNode.DeepEquals(current, saved), "docs/api/openapi.json is out of date: save a fresh copy.");
    }

    // The folder this source file is in is Aether.Tests, one below the repository root.
    private static string RepositoryRoot([CallerFilePath] string thisFile = "") =>
        Path.GetDirectoryName(Path.GetDirectoryName(thisFile))!;
}
