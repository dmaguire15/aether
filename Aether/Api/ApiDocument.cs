using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Aether.Api;

/// <summary>
/// The OpenAPI document: a machine-readable description of every /api/v1
/// endpoint (its URL, what it takes, what it can answer). Tools read it to
/// generate the Swift app's networking code, so it has to be accurate.
/// </summary>
/// <remarks>
/// Most of it is worked out by the framework from the endpoints themselves:
/// the handler's parameters and its <c>Results&lt;...&gt;</c> return type say
/// what goes in and what can come out. The names (WithName), summaries and the
/// extra status codes are added where each endpoint is mapped. This class adds
/// what the endpoints can't say about themselves: which ones need signing in,
/// and how.
///
/// Served at /openapi/v1.json in Development only (Program.cs). A copy is kept
/// in docs/api/openapi.json.
/// </remarks>
internal static class ApiDocument
{
    public const string BearerSchemeName = "Bearer";

    public static void Configure(OpenApiOptions options)
    {
        // Only the API; the website's own endpoints (signing out) aren't part of it.
        options.ShouldInclude = description =>
            description.RelativePath?.StartsWith("api/", StringComparison.OrdinalIgnoreCase) == true;

        options.AddDocumentTransformer((document, context, cancellationToken) =>
        {
            document.Info = new OpenApiInfo
            {
                Title = "Aether API",
                Version = "v1",
                Description =
                    "The vault's folders, notes and files, for the Aether apps. Sign in with POST /api/v1/auth/login, "
                    + "then send the access token as \"Authorization: Bearer <token>\". Every error answer is "
                    + "{ \"error\": \"message for the user\" }. See docs/api/README.md.",
            };

            // No server address: the same document describes the local server
            // and the live one, and the app supplies its own base URL.
            document.Servers = [];

            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
            document.Components.SecuritySchemes[BearerSchemeName] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                Description =
                    "The accessToken from /api/v1/auth/login or /api/v1/auth/refresh. (The website signs in with "
                    + "its login cookie instead, and also sends an anti-forgery token with every change.)",
            };

            SimplifyOptionalProperties(document);
            RemoveUnusedSchemas(document);
            return Task.CompletedTask;
        });

        // Enums (TrashKind) go out as words; say they are strings, which some
        // generators need to make a Swift enum of them.
        options.AddSchemaTransformer((schema, context, cancellationToken) =>
        {
            if (schema.Enum is { Count: > 0 } && schema.Type is null)
                schema.Type = JsonSchemaType.String;
            return Task.CompletedTask;
        });

        // Every endpoint that needs a signed-in user says so, so a generated
        // client knows to send the token. Sign-in itself doesn't.
        options.AddOperationTransformer((operation, context, cancellationToken) =>
        {
            var metadata = context.Description.ActionDescriptor.EndpointMetadata;
            var needsSignIn = metadata.OfType<IAuthorizeData>().Any() && !metadata.OfType<IAllowAnonymous>().Any();
            if (needsSignIn)
            {
                operation.Security ??= [];
                operation.Security.Add(new OpenApiSecurityRequirement
                {
                    [new OpenApiSecuritySchemeReference(BearerSchemeName, context.Document)] = [],
                });
            }
            return Task.CompletedTask;
        });
    }

    // An optional property that may also be null (a PATCH's "move") comes out
    // as "either null or a MoveTarget", which generators turn into an awkward
    // wrapper type. Not being required already says it can be left out, so
    // describe it as just a MoveTarget. (The server still accepts an explicit
    // null.) Done on the finished document, once the framework has moved the
    // shared schemas into its components section.
    private static void SimplifyOptionalProperties(OpenApiDocument document)
    {
        foreach (var schema in document.Components?.Schemas?.Values ?? [])
        {
            if (schema is not OpenApiSchema { Properties: { Count: > 0 } properties } objectSchema)
                continue;

            foreach (var (name, property) in properties.ToList())
            {
                if (objectSchema.Required?.Contains(name) == true
                    || property is not OpenApiSchema { OneOf: [var first, var second] })
                    continue;
                if (IsNullOnly(first))
                    properties[name] = second;
                else if (IsNullOnly(second))
                    properties[name] = first;
            }
        }
    }

    // Drops shared schemas that nothing refers to any more, so a generated
    // client has no unused types. (The upload's form starts out described as a
    // list of key-value pairs, before DescribeUploadForm replaces it.)
    private static void RemoveUnusedSchemas(OpenApiDocument document)
    {
        var schemas = document.Components?.Schemas;
        if (schemas is null)
            return;

        var pending = new Stack<IOpenApiSchema>();
        foreach (var path in document.Paths.Values)
        {
            foreach (var operation in path.Operations?.Values.ToList() ?? [])
            {
                foreach (var parameter in operation.Parameters ?? [])
                    Push(parameter.Schema);
                foreach (var media in operation.RequestBody?.Content?.Values.ToList() ?? [])
                    Push(media.Schema);
                foreach (var response in operation.Responses?.Values.ToList() ?? [])
                {
                    foreach (var media in response.Content?.Values.ToList() ?? [])
                        Push(media.Schema);
                }
            }
        }

        var used = new HashSet<string>();
        while (pending.TryPop(out var schema))
        {
            if (schema is OpenApiSchemaReference reference)
            {
                if (reference.Reference.Id is { } id && used.Add(id) && schemas.TryGetValue(id, out var target))
                    pending.Push(target);
                continue;
            }
            foreach (var child in (schema.Properties?.Values ?? []).Concat(schema.OneOf ?? []).Concat(schema.AnyOf ?? []).Concat(schema.AllOf ?? []))
                pending.Push(child);
            Push(schema.Items);
            Push(schema.AdditionalProperties);
        }

        foreach (var name in schemas.Keys.Where(name => !used.Contains(name)).ToList())
            schemas.Remove(name);

        void Push(IOpenApiSchema? schema)
        {
            if (schema is not null)
                pending.Push(schema);
        }
    }

    private static bool IsNullOnly(IOpenApiSchema schema) => schema is OpenApiSchema { Type: JsonSchemaType.Null };
}
