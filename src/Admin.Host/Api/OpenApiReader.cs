using System.Text.Json;
using System.Text.Json.Nodes;
using Admin.Host.Config;

namespace Admin.Host.Api;

/// <summary>
/// Turns a service's OpenAPI document into operations addressed through the gateway, which adds
/// <c>/api</c> in front of the service's own path (Gateway.Api appsettings.json, <c>PathRemovePrefix: /api</c>).
/// </summary>
public static class OpenApiReader
{
    private const string GatewayPrefix = "/api";

    private static readonly string[] Methods = ["get", "put", "post", "delete", "options", "head", "patch"];

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>
    /// The document's operations, sent through the gateway with the policy <paramref name="stack"/>'s routes give;
    /// or, with <paramref name="directUrl"/>, to that service's own URL with no gateway policy, for a stack service
    /// the gateway does not front.
    /// </summary>
    public static IReadOnlyList<ApiOperation> Read(
        string source,
        JsonElement document,
        string gatewayUrl,
        StackServices stack,
        string? directUrl = null)
    {
        List<ApiOperation> operations = [];

        if (!document.TryGetProperty("paths", out JsonElement paths) || paths.ValueKind != JsonValueKind.Object)
        {
            return operations;
        }

        JsonElement schemas = document.TryGetProperty("components", out JsonElement components) && components.TryGetProperty(
            "schemas",
            out JsonElement s) ? s : default;

        // RunLocallyExamples holds the platform's bodies; a manifest service's operation of the same id is another.
        bool platform = StackServices.Platform.All.Any(p => p.Name == source);

        foreach (JsonProperty path in paths.EnumerateObject())
        {
            foreach (JsonProperty entry in path.Value.EnumerateObject().Where(e => Methods.Contains(e.Name)))
            {
                string method = entry.Name.ToUpperInvariant();
                string? operationId = entry.Value.TryGetProperty("operationId", out JsonElement id) ? id.GetString() : null;
                string name = operationId ?? $"{method} {path.Name}";
                string gatewayPath = GatewayPrefix + path.Name;
                string url = directUrl is null
                    ? gatewayUrl.TrimEnd('/') + gatewayPath
                    : directUrl.TrimEnd('/') + path.Name;
                // An operation's parameter overrides the path item's with the same name and location (OpenAPI 3, Operation Object).
                List<(string In, ApiParameter Parameter)> own = [.. Parameters(entry.Value)];
                List<(string In, ApiParameter Parameter)> parameters =
                [
                    .. Parameters(path.Value).Where(p => !own.Any(o => o.In == p.In && o.Parameter.Name == p.Parameter.Name)),
                    .. own,
                ];
                string? example =
                    (platform ? RunLocallyExamples.For(operationId) : null) ?? Example(entry.Value, schemas);

                operations.Add(new ApiOperation(
                    $"{source}:{name}",
                    source,
                    name,
                    method,
                    url,
                    [.. parameters.Where(p => p.In == "path").Select(p => p.Parameter)],
                    [.. parameters.Where(p => p.In == "query").Select(p => p.Parameter)],
                    example,
                    HasCommandId(example),
                    directUrl is null ? stack.PolicyFor(method, gatewayPath) : GatewayRoutes.Direct,
                    true));
            }
        }

        return operations;
    }

    private static IEnumerable<(string In, ApiParameter Parameter)> Parameters(JsonElement owner)
    {
        if (!owner.TryGetProperty("parameters", out JsonElement parameters))
        {
            yield break;
        }

        foreach (JsonElement parameter in parameters.EnumerateArray())
        {
            if (parameter.TryGetProperty("name", out JsonElement name) && parameter.TryGetProperty(
                "in",
                out JsonElement location))
            {
                bool required = parameter.TryGetProperty("required", out JsonElement r) && r.ValueKind == JsonValueKind.True;
                string? type = parameter.TryGetProperty("schema", out JsonElement schema) ? ExampleBuilder.TypeOf(schema) : null;

                yield return (location.GetString()!, new ApiParameter(name.GetString()!, required, type));
            }
        }
    }

    /// <summary>
    /// The document's own example where the media type declares one (blueprint-backend's <c>WithRequestExample</c>
    /// puts it there), otherwise a placeholder built from the schema.
    /// </summary>
    private static string? Example(JsonElement operation, JsonElement schemas)
    {
        if (!operation.TryGetProperty("requestBody", out JsonElement body)
            || !body.TryGetProperty("content", out JsonElement content)
            || !content.TryGetProperty("application/json", out JsonElement json))
        {
            return null;
        }

        if (json.TryGetProperty("example", out JsonElement declared))
        {
            return JsonNode.Parse(declared.GetRawText())?.ToJsonString(Indented);
        }

        return json.TryGetProperty("schema", out JsonElement schema) ? ExampleBuilder.Build(schema, schemas)?.ToJsonString(Indented) : null;
    }

    private static bool HasCommandId(string? example)
    {
        if (example is null)
        {
            return false;
        }

        return JsonNode.Parse(example) is JsonObject body && body.ContainsKey("commandId");
    }
}
