using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Admin.Host.Api;
using Admin.Host.Stack;

namespace Admin.Host.Config;

public enum ManifestState
{
    Absent,
    Loaded,
    Refused,
}

/// <summary>
/// What reading <see cref="AdminOptions.ServiceManifest"/> came to: <see cref="Services"/> holds rows only when it
/// loaded, and <see cref="Errors"/> every check it failed when it was refused (adopter manifest design §5.6).
/// </summary>
public sealed record ManifestLoad(
    ManifestState State, string? Path, IReadOnlyList<PlatformService> Services, IReadOnlyList<string> Errors)
{
    public static readonly ManifestLoad None = new(ManifestState.Absent, null, [], []);

    public static ManifestLoad Refused(string path, IReadOnlyList<string> errors) =>
        new(ManifestState.Refused, path, [], errors);
}

/// <summary>
/// The adopter's service manifest, read once at start (adopter manifest design §3 to §5). Its services are read, and
/// a queue, route or span row refuses it rather than half read; every failure is collected, and any one refuses the
/// whole file. A row's <see cref="PlatformService.BackendNamespace"/> is empty: its owner is in the adopter's code.
/// </summary>
public static partial class AdopterManifest
{
    public const string Key = "Admin:ServiceManifest";

    public const int MaxBytes = 256 * 1024;

    public const int MaxServices = 32;

    public const int MaxString = 256;

    private static readonly string[] TopKeys = ["schemaVersion", "owner", "services", "queues", "routes", "spans"];

    private static readonly string[] Unread = ["queues", "routes", "spans"];

    private static readonly string[] ServiceKeys =
        ["name", "composeService", "url", "openApi", "gatewayPrefix", "spanService", "owner"];

    // Compared as written and never resolved: a name that resolves to loopback today may not tomorrow (§5.2).
    private static readonly string[] LoopbackHosts = ["localhost", "127.0.0.1", "[::1]"];

    /// <summary>
    /// Reads the file <see cref="AdminOptions.ServiceManifest"/> names, resolved against <paramref name="baseDir"/>.
    /// </summary>
    public static ManifestLoad Load(AdminOptions options, string baseDir)
    {
        if (string.IsNullOrWhiteSpace(options.ServiceManifest))
        {
            return ManifestLoad.None;
        }

        string path = options.ServiceManifest;

        try
        {
            path = Path.GetFullPath(options.ServiceManifest, baseDir);
            FileInfo file = new(path);

            if (!file.Exists)
            {
                return ManifestLoad.Refused(path, [$"{Key} names '{path}', which does not exist."]);
            }

            if (file.Length > MaxBytes)
            {
                return ManifestLoad.Refused(
                    path, [$"The file is {file.Length} bytes; a manifest holds at most {MaxBytes}."]);
            }

            return Read(path, File.ReadAllText(path), options);
        }
        catch (Exception e)
            when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return ManifestLoad.Refused(path, [$"The file could not be read: {e.Message}"]);
        }
    }

    /// <summary>Checks <paramref name="json"/> as the manifest at <paramref name="path"/>; builds its rows.</summary>
    public static ManifestLoad Read(string path, string json, AdminOptions options)
    {
        JsonDocument document;

        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException e)
        {
            return ManifestLoad.Refused(path, [$"The file is not JSON: {e.Message}"]);
        }

        using (document)
        {
            List<string> errors = [];
            List<PlatformService> services = Shape(document.RootElement, errors);
            Loopback(services, options, errors);
            Additive(services, errors);
            Consistent(services, errors);

            return errors.Count == 0
                ? new ManifestLoad(ManifestState.Loaded, path, services, [])
                : ManifestLoad.Refused(path, errors);
        }
    }

    // §5.1: required fields, types, no unknown or repeated key, every bound.
    private static List<PlatformService> Shape(JsonElement root, List<string> errors)
    {
        List<PlatformService> services = [];

        if (root.ValueKind != JsonValueKind.Object)
        {
            errors.Add("The manifest is not a JSON object.");

            return services;
        }

        Dictionary<string, JsonElement> top = Fields(root, "The manifest", TopKeys, errors);

        if (!top.TryGetValue("schemaVersion", out JsonElement version))
        {
            errors.Add("The manifest has no schemaVersion.");
        }
        else if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int number) || number != 1)
        {
            errors.Add($"schemaVersion is {version.GetRawText()}; this console reads 1.");
        }

        _ = Text(top, "owner", "The manifest", required: true, errors);

        foreach (string table in Unread)
        {
            if (top.TryGetValue(table, out JsonElement rows)
                && (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > 0))
            {
                errors.Add($"'{table}' rows are not read by this console yet; leave the array out or empty.");
            }
        }

        if (!top.TryGetValue("services", out JsonElement array))
        {
            return services;
        }

        if (array.ValueKind != JsonValueKind.Array)
        {
            errors.Add("services is not an array.");

            return services;
        }

        if (array.GetArrayLength() > MaxServices)
        {
            errors.Add($"services has {array.GetArrayLength()} rows; a manifest holds at most {MaxServices}.");

            return services;
        }

        int index = 0;

        foreach (JsonElement row in array.EnumerateArray())
        {
            string where = $"services[{index++}]";

            if (row.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"{where} is not an object.");

                continue;
            }

            Dictionary<string, JsonElement> fields = Fields(row, where, ServiceKeys, errors);
            int before = errors.Count;
            string? name = Text(fields, "name", where, required: true, errors);
            string? compose = Text(fields, "composeService", where, required: true, errors);
            string? url = Text(fields, "url", where, required: false, errors);
            string? prefix = Text(fields, "gatewayPrefix", where, required: false, errors);
            string? span = Text(fields, "spanService", where, required: false, errors);
            _ = Text(fields, "owner", where, required: true, errors);
            bool openApi = false;

            if (fields.TryGetValue("openApi", out JsonElement flag))
            {
                if (flag.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    openApi = flag.GetBoolean();
                }
                else
                {
                    errors.Add($"{where}.openApi is not true or false.");
                }
            }

            IdentifierOnly(name, $"{where}.name", errors);
            IdentifierOnly(compose, $"{where}.composeService", errors);

            if (prefix is not null && !prefix.StartsWith('/'))
            {
                errors.Add($"{where}.gatewayPrefix '{prefix}' does not start with '/'.");
            }

            if (openApi && url is null)
            {
                errors.Add($"{where} has openApi true and no url to read the document from.");
            }

            if (errors.Count == before)
            {
                Func<AdminOptions, string>? selector = url is null ? null : _ => url;
                services.Add(new PlatformService(name!, compose!, selector, openApi, prefix, string.Empty, span));
            }
        }

        return services;
    }

    // §5.2 and §5.3: a URL names a loopback host as written, and no origin the host already reaches.
    private static void Loopback(List<PlatformService> services, AdminOptions options, List<string> errors)
    {
        AdminOptions none = new();
        HashSet<int> known = [.. KnownPorts(options)];
        Dictionary<int, string> taken = [];

        foreach (PlatformService service in services.Where(s => s.Url is not null))
        {
            string url = service.Url!(none);

            if (PortOf(url) is not { } port)
            {
                errors.Add($"Service '{service.Name}' url '{url}' is not http(s) on localhost, 127.0.0.1 or [::1], "
                    + "with a path of '/' or none, and no user information, query or fragment.");
            }
            else if (known.Contains(port))
            {
                errors.Add(
                    $"Service '{service.Name}' url '{url}' is on port {port}, a surface the console already reaches.");
            }
            else if (!taken.TryAdd(port, service.Name))
            {
                errors.Add($"Service '{service.Name}' url '{url}' is on port {port}, which '{taken[port]}' holds.");
            }
        }
    }

    // §5.4: a manifest adds; a name the platform or another row has is a clash.
    private static void Additive(List<PlatformService> services, List<string> errors)
    {
        Clash("name", s => s.Name);
        Clash("composeService", s => s.ComposeService);
        Clash("spanService", s => s.SpanService);

        void Clash(string field, Func<PlatformService, string?> of)
        {
            HashSet<string> seen = [.. PlatformServices.All.Select(of).OfType<string>()];

            // A name is also a probe row's and an operation group's, so the host's own rows and groups are taken.
            if (field == "name")
            {
                seen.UnionWith(PlatformProbe.Surfaces.Select(s => s.Name));
                seen.UnionWith(CuratedOperations.All(new AdminOptions()).Select(o => o.Source));
            }

            foreach (string value in services.Select(of).OfType<string>())
            {
                if (!seen.Add(value))
                {
                    errors.Add($"{field} '{value}' is already the host's; a manifest adds services and changes none.");
                }
            }
        }
    }

    // §5.5: a service's gateway prefix is one of the manifest's own routes, and this slice reads none.
    private static void Consistent(List<PlatformService> services, List<string> errors)
    {
        foreach (PlatformService service in services.Where(s => s.GatewayPrefix is not null))
        {
            errors.Add($"'{service.Name}' gatewayPrefix '{service.GatewayPrefix}' is no route of this manifest.");
        }
    }

    /// <summary>
    /// The port of a loopback http(s) URL written as §5.2 allows, or null. Read from the text rather than through
    /// <see cref="Uri"/>, which would normalise a host such as <c>127.1</c> into one the check accepts.
    /// </summary>
    internal static int? PortOf(string url)
    {
        int defaultPort = url.StartsWith("http://", StringComparison.Ordinal) ? 80
            : url.StartsWith("https://", StringComparison.Ordinal) ? 443
            : 0;

        if (defaultPort == 0)
        {
            return null;
        }

        string rest = url[(url.IndexOf("://", StringComparison.Ordinal) + 3)..];
        int slash = rest.IndexOf('/', StringComparison.Ordinal);
        string authority = slash < 0 ? rest : rest[..slash];

        if (slash >= 0 && rest[slash..] != "/")
        {
            return null;
        }

        int colon = authority.LastIndexOf(':');
        string host = colon > authority.LastIndexOf(']') ? authority[..colon] : authority;

        if (!LoopbackHosts.Contains(host, StringComparer.Ordinal))
        {
            return null;
        }

        if (host.Length == authority.Length)
        {
            return defaultPort;
        }

        string digits = authority[(colon + 1)..];

        return digits.Length is > 0 and <= 5
            && digits.All(char.IsAsciiDigit)
            && int.Parse(digits, CultureInfo.InvariantCulture) is > 0 and <= 65535 and var port
                ? port
                : null;
    }

    // Every loopback URL AdminOptions holds, read by reflection so a URL key added later is covered, and Admin:Port.
    private static IEnumerable<int> KnownPorts(AdminOptions options)
    {
        yield return options.Port;

        foreach (System.Reflection.PropertyInfo property in typeof(AdminOptions).GetProperties())
        {
            if (property.PropertyType == typeof(string)
                && property.GetValue(options) is string value
                && Uri.TryCreate(value, UriKind.Absolute, out Uri? uri)
                && !uri.IsFile
                && uri.IsLoopback
                && uri.Port > 0)
            {
                yield return uri.Port;
            }
        }
    }

    private static void IdentifierOnly(string? value, string where, List<string> errors)
    {
        if (value is not null && !Identifier().IsMatch(value))
        {
            errors.Add($"{where} '{value}' is not lower-case letters, digits and hyphens, starting with a letter.");
        }
    }

    private static Dictionary<string, JsonElement> Fields(
        JsonElement element, string where, string[] allowed, List<string> errors)
    {
        Dictionary<string, JsonElement> fields = new(StringComparer.Ordinal);

        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
            {
                errors.Add($"{where} has the unknown key '{property.Name}'.");
            }
            else if (!fields.TryAdd(property.Name, property.Value))
            {
                errors.Add($"{where} has the key '{property.Name}' twice.");
            }
        }

        return fields;
    }

    private static string? Text(
        Dictionary<string, JsonElement> fields, string key, string where, bool required, List<string> errors)
    {
        if (!fields.TryGetValue(key, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
        {
            if (required)
            {
                errors.Add($"{where} has no {key}.");
            }

            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            errors.Add($"{where}.{key} is not a string.");

            return null;
        }

        string text = value.GetString()!;

        if (text.Length is 0 or > MaxString)
        {
            errors.Add($"{where}.{key} is {text.Length} characters; it takes 1 to {MaxString}.");

            return null;
        }

        return text;
    }

    /// <summary>Logs what start made of the manifest: a refused one with its path and every failure (§5.6).</summary>
    public static void Log(ManifestLoad load, ILogger logger)
    {
        if (load.State == ManifestState.Refused)
        {
            LogRefused(logger, load.Path, string.Join(" ", load.Errors));
        }
        else if (load.State == ManifestState.Loaded)
        {
            LogLoaded(logger, load.Path, load.Services.Count);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The service manifest {Path} was refused; the console runs on the platform's alone: {Errors}")]
    private static partial void LogRefused(ILogger logger, string? path, string errors);

    [LoggerMessage(Level = LogLevel.Information, Message = "The service manifest {Path} added {Count} services")]
    private static partial void LogLoaded(ILogger logger, string? path, int count);

    [GeneratedRegex(@"^[a-z][a-z0-9-]*\z")]
    private static partial Regex Identifier();
}
