using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Admin.Host.Api;
using Admin.Host.Broker;
using Admin.Host.Stack;
using Admin.Host.Trace;

namespace Admin.Host.Config;

public enum ManifestState
{
    Absent,
    Loaded,
    Refused,
}

/// <summary>
/// What reading <see cref="AdminOptions.ServiceManifest"/> came to: <see cref="Services"/>, <see cref="Queues"/> and
/// <see cref="Routes"/> hold rows only when it loaded, and <see cref="Errors"/> every check it failed when it was
/// refused (adopter manifest design §5.6).
/// </summary>
public sealed record ManifestLoad(
    ManifestState State,
    string? Path,
    IReadOnlyList<PlatformService> Services,
    IReadOnlyList<PlatformQueue> Queues,
    IReadOnlyList<(string? Method, string Prefix, string Policy)> Routes,
    IReadOnlyList<string> Errors)
{
    public static readonly ManifestLoad None = new(ManifestState.Absent, null, [], [], [], []);

    public static ManifestLoad Refused(string path, IReadOnlyList<string> errors) =>
        new(ManifestState.Refused, path, [], [], [], errors);

    /// <summary>
    /// The Compose files a loaded manifest names (adopter manifest design §4.5), absolute and in its order: each line
    /// <see cref="Compose.ComposeService"/> runs adds them to its <c>-f</c> list after the platform's file.
    /// </summary>
    public IReadOnlyList<string> ComposeFiles { get; init; } = [];

    /// <summary>
    /// The span rows a loaded manifest names (adopter manifest design §4.4), in its order:
    /// <see cref="StackServices.Spans"/> puts them between the platform's labelled rows and its generic ones.
    /// </summary>
    public IReadOnlyList<SpanRule> Spans { get; init; } = [];

    /// <summary>
    /// The processes a loaded manifest names (adopter manifest design §4.6), in its order: the Scenario screen's
    /// process strip reads each (§6.1). The platform's own process is no row of it (§1).
    /// </summary>
    public IReadOnlyList<ManifestProcess> Processes { get; init; } = [];

    /// <summary>
    /// The manifest's own name, which marks its scenarios in the library (adopter manifest design §4, §6.2).
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// Where in the adopter's stack the manifest is written down, which the page names beside a scenario (§6.2).
    /// </summary>
    public string? Owner { get; init; }

    /// <summary>
    /// A loaded manifest's scenarios in its order (§4.7), each with what §5.8 found in it; a refused manifest has none.
    /// </summary>
    public IReadOnlyList<ManifestScenario> Scenarios { get; init; } = [];
}

/// <summary>
/// A process of the adopter's that its service reads with blueprint-backend's <c>MapProcessState</c> (adopter manifest
/// design §4.6): <see cref="Read"/> is a path with one whole segment <c>{id}</c>, and <see cref="Key"/> names the id
/// the console fills it with.
/// </summary>
public sealed record ManifestProcess(string Name, string Service, string Read, string Key, string Owner)
{
    /// <summary>The read's segment the console fills with the instance's id.</summary>
    public const string IdSegment = "{id}";

    /// <summary>
    /// The URL the read is sent to: through the gateway when <paramref name="service"/> has a gateway prefix, on its
    /// own url when it has none, as its operations are (§4.6).
    /// </summary>
    public string UrlOf(PlatformService service, AdminOptions options) =>
        (service.GatewayPrefix is null ? service.Url!(options) : options.GatewayUrl).TrimEnd('/') + Read;
}

/// <summary>
/// The adopter's service manifest, read once at start (adopter manifest design §3 to §5). Every failure is collected
/// and refuses the whole file, but for one inside a scenario, which refuses that scenario (§5.8). A queue's
/// <see cref="PlatformQueue.BackendSymbol"/> is its owner, which is in the adopter's code.
/// </summary>
public static partial class AdopterManifest
{
    public const string Key = "Admin:ServiceManifest";

    public const int MaxBytes = 256 * 1024;

    public const int MaxServices = 32;

    public const int MaxQueues = 128;

    public const int MaxRoutes = 128;

    public const int MaxSpans = 64;

    public const int MaxString = 256;

    public const int MaxComposeFiles = 8;

    public const int MaxProcesses = 8;

    /// <summary>The one id a screen holds for a process instance: the order a Scenario run placed (§4.6).</summary>
    public const string OrderKey = "order";

    private static readonly string[] TopKeys =
    [
        "schemaVersion",
        "name",
        "owner",
        "composeFiles",
        "services",
        "queues",
        "routes",
        "spans",
        "processes",
        "scenarios",
    ];

    // What schemaVersion 2 adds, which a 1 may not hold (§4).
    private static readonly string[] VersionTwoKeys = ["name", "scenarios"];

    // What Compose reads as a Compose file by its name (§4.5).
    private static readonly string[] ComposeExtensions = [".yml", ".yaml"];

    // How this file system compares two paths: a containment or a repeat is judged as the OS would open the file.
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static readonly string[] ServiceKeys =
        ["name", "composeService", "url", "openApi", "gatewayPrefix", "spanService", "owner"];

    private static readonly string[] QueueKeys = ["name", "consumer", "service", "owner"];

    private static readonly string[] RouteKeys = ["method", "prefix", "policy", "owner"];

    private static readonly string[] SpanKeys = ["messageUrn", "service", "label", "why"];

    private static readonly string[] ProcessKeys = ["name", "service", "read", "key", "owner"];

    // The methods an OpenAPI document names, as the gateway's route table spells them.
    private static readonly string[] Methods = ["GET", "PUT", "POST", "DELETE", "OPTIONS", "HEAD", "PATCH"];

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
                    path,
                    [$"The file is {file.Length} bytes; a manifest holds at most {MaxBytes}."]);
            }

            return Read(path, File.ReadAllText(path), options);
        }
        catch (Exception e)
            when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
                or InvalidOperationException) // the last is half a surrogate pair in a string or a key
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
            JsonElement root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                return ManifestLoad.Refused(path, ["The manifest is not a JSON object."]);
            }

            Dictionary<string, JsonElement> top = Fields(root, "The manifest", TopKeys, errors);
            string? name = Header(top, errors, out string? owner);
            JsonElement? scenarios = ScenarioArray(top, errors);
            List<string> composeFiles = ComposeFilesOf(top, path, errors);
            // The rows the checks across tables are not judged against, by name: their own failures are said already.
            HashSet<string> failedServices = new(StringComparer.Ordinal);
            HashSet<string> failedRoutes = new(StringComparer.Ordinal);
            List<PlatformService> services =
                Rows(top, "services", MaxServices, ServiceKeys, ServiceOf, errors, failedServices);
            List<PlatformQueue> queues = Rows(top, "queues", MaxQueues, QueueKeys, QueueOf, errors);
            List<(string?, string, string)> routes =
                Rows(top, "routes", MaxRoutes, RouteKeys, RouteOf, errors, failedRoutes, "prefix");
            List<SpanRow> spans = Rows(top, "spans", MaxSpans, SpanKeys, SpanOf, errors);
            List<ManifestProcess> processes = Rows(top, "processes", MaxProcesses, ProcessKeys, ProcessOf, errors);
            Loopback(services, options, errors);
            Additive(services, errors);
            AdditiveQueues(queues, errors);
            AdditiveRoutes(routes, errors);
            AdditiveSpans(spans, errors);
            AdditiveProcesses(processes, errors);
            Consistent(
                services,
                [.. queues.Where(q => q.Service is null || !failedServices.Contains(q.Service))],
                routes,
                failedRoutes,
                errors);
            ConsistentSpans(
                services,
                [.. spans.Where(s => s.Service is null || !failedServices.Contains(s.Service))],
                errors);
            ConsistentProcesses(services, [.. processes.Where(p => !failedServices.Contains(p.Service))], errors);

            return errors.Count == 0
                ? new ManifestLoad(ManifestState.Loaded, path, services, queues, routes, [])
                {
                    ComposeFiles = composeFiles,
                    Spans = [.. spans.Select(s => SpanRecogniser.Consumes(
                        s.Urn,
                        services.FirstOrDefault(v => v.Name == s.Service)?.SpanService,
                        s.Label,
                        s.Why))],
                    Processes = processes,
                    Name = name,
                    Owner = owner,
                    Scenarios = scenarios is { } array ? ScenariosOf(array, processes) : [],
                }
                : ManifestLoad.Refused(path, errors);
        }
    }

    // §4 and §5.1: the schema version, the owner, and at 2 the manifest's name; a 1 holds no name and no scenarios, so
    // a manifest says which step kinds it was written for.
    private static string? Header(Dictionary<string, JsonElement> top, List<string> errors, out string? owner)
    {
        int number = 0;

        if (!top.TryGetValue("schemaVersion", out JsonElement version))
        {
            errors.Add("The manifest has no schemaVersion.");
        }
        else if (version.ValueKind != JsonValueKind.Number
            || !version.TryGetInt32(out number)
            || number is not (1 or 2))
        {
            errors.Add($"schemaVersion is {version.GetRawText()}; this console reads 1 and 2.");
        }

        owner = Text(top, "owner", "The manifest", required: true, errors);

        if (number == 1)
        {
            foreach (string key in VersionTwoKeys.Where(top.ContainsKey))
            {
                errors.Add($"The manifest holds {key}, which schemaVersion 1 does not; they come with 2.");
            }

            return null;
        }

        string? name = Text(top, "name", "The manifest", required: number == 2, errors);
        IdentifierOnly(name, "The manifest's name", errors);

        return name;
    }

    // §5.1: of the scenarios, the array and its bound alone; what each holds is §5.8's, read once the rest has passed.
    private static JsonElement? ScenarioArray(Dictionary<string, JsonElement> top, List<string> errors)
    {
        if (!top.TryGetValue("scenarios", out JsonElement array))
        {
            return null;
        }

        if (array.ValueKind != JsonValueKind.Array)
        {
            errors.Add("scenarios is not an array.");

            return null;
        }

        if (array.GetArrayLength() > MaxScenarios)
        {
            errors.Add($"scenarios has {array.GetArrayLength()} rows; a manifest holds at most {MaxScenarios}.");
        }

        return array;
    }

    // §4.5 and §5.1: each file is relative to the manifest's directory and inside it, a Compose file by its name,
    // there, and named once; Compose fails every line on a file that is not there, the platform's lines too.
    private static List<string> ComposeFilesOf(Dictionary<string, JsonElement> top, string path, List<string> errors)
    {
        List<string> files = [];

        if (!top.TryGetValue("composeFiles", out JsonElement array))
        {
            return files;
        }

        if (array.ValueKind != JsonValueKind.Array)
        {
            errors.Add("composeFiles is not an array.");

            return files;
        }

        if (array.GetArrayLength() > MaxComposeFiles)
        {
            errors.Add($"composeFiles has {array.GetArrayLength()} files; a manifest names at most {MaxComposeFiles}.");
        }

        string directory = Path.GetDirectoryName(Path.GetFullPath(path)) ?? Path.GetFullPath(path);
        string inside = Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar;
        int index = 0;

        foreach (JsonElement element in array.EnumerateArray())
        {
            string where = $"composeFiles[{index++}]";
            string? file = element.ValueKind == JsonValueKind.String ? element.GetString() : null;

            if (file is null || file.Length is 0 or > MaxString)
            {
                errors.Add($"{where} is not a string of 1 to {MaxString} characters.");
            }
            else if (Path.IsPathRooted(file))
            {
                errors.Add($"{where} '{file}' is not relative to the manifest's directory.");
            }
            else if (!ComposeExtensions.Any(e => file.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
            {
                errors.Add($"{where} '{file}' does not end in {string.Join(" or ", ComposeExtensions)}.");
            }
            else if (FullPath(file, directory) is not { } full)
            {
                errors.Add($"{where} '{file}' is not a path.");
            }
            else if (!full.StartsWith(inside, PathComparison))
            {
                errors.Add($"{where} '{file}' resolves to '{full}', outside the manifest's directory '{directory}'.");
            }
            else if (!File.Exists(full))
            {
                errors.Add($"{where} '{file}' resolves to '{full}', which does not exist.");
            }
            else if (files.Any(f => string.Equals(f, full, PathComparison)))
            {
                errors.Add($"{where} '{file}' resolves to '{full}', which the manifest names already.");
            }
            else
            {
                files.Add(full);
            }
        }

        return files;

        static string? FullPath(string file, string directory)
        {
            try
            {
                return Path.GetFullPath(file, directory);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return null;
            }
        }
    }

    // §5.1: a table is an array within its bound, each row an object of its keys; a row with no failure is built, and
    // one with a failure leaves what nameKey holds in failed.
    private static List<T> Rows<T>(
        Dictionary<string, JsonElement> top,
        string table,
        int max,
        string[] keys,
        Func<Dictionary<string, JsonElement>, string, List<string>, T> build,
        List<string> errors,
        HashSet<string>? failed = null,
        string nameKey = "name")
    {
        List<T> rows = [];

        if (!top.TryGetValue(table, out JsonElement array))
        {
            return rows;
        }

        if (array.ValueKind != JsonValueKind.Array)
        {
            errors.Add($"{table} is not an array.");

            return rows;
        }

        if (array.GetArrayLength() > max)
        {
            errors.Add($"{table} has {array.GetArrayLength()} rows; a manifest holds at most {max}.");
        }

        int index = 0;

        foreach (JsonElement row in array.EnumerateArray())
        {
            string where = $"{table}[{index++}]";

            if (row.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"{where} is not an object.");

                continue;
            }

            int before = errors.Count;
            T built = build(Fields(row, where, keys, errors), where, errors);

            if (errors.Count == before)
            {
                rows.Add(built);
            }
            else if (row.TryGetProperty(nameKey, out JsonElement name) && name.ValueKind == JsonValueKind.String)
            {
                failed?.Add(name.GetString()!);
            }
        }

        return rows;
    }

    // §4.1: a service row.
    private static PlatformService ServiceOf(Dictionary<string, JsonElement> fields, string where, List<string> errors)
    {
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

        Func<AdminOptions, string>? selector = url is null ? null : _ => url;

        return new PlatformService(name ?? "", compose ?? "", selector, openApi, prefix, string.Empty, span);
    }

    // §4.2: a queue row; its owner stands where a platform row's backend constant does.
    private static PlatformQueue QueueOf(Dictionary<string, JsonElement> fields, string where, List<string> errors)
    {
        string? name = Text(fields, "name", where, required: true, errors);
        string? consumer = Text(fields, "consumer", where, required: true, errors);
        string? service = Text(fields, "service", where, required: true, errors);
        string? owner = Text(fields, "owner", where, required: true, errors);

        if (name is not null && !QueueName().IsMatch(name))
        {
            errors.Add($"{where}.name '{name}' is not letters, digits, '.', '_', ':' and '-'.");
        }
        else if (name is not null && ParkedQueues.KindOf(name) is { } kind)
        {
            errors.Add(
                $"{where}.name '{name}' is a parked queue ({kind.Name}); name its endpoint, whose twins follow it.");
        }

        return new PlatformQueue(name ?? "", consumer ?? "", owner ?? "", service ?? "");
    }

    // §4.3: a route row; a method left out or null is any method.
    private static (string?, string, string) RouteOf(
        Dictionary<string, JsonElement> fields,
        string where,
        List<string> errors)
    {
        string? method = Text(fields, "method", where, required: false, errors);
        string? prefix = Text(fields, "prefix", where, required: true, errors);
        string? policy = Text(fields, "policy", where, required: true, errors);
        _ = Text(fields, "owner", where, required: true, errors);

        if (method is not null && !Methods.Contains(method, StringComparer.Ordinal))
        {
            errors.Add($"{where}.method '{method}' is not null or one of {string.Join(", ", Methods)}.");
        }

        if (prefix is not null && !prefix.StartsWith('/'))
        {
            errors.Add($"{where}.prefix '{prefix}' does not start with '/'.");
        }

        return (method, prefix ?? "", policy ?? "");
    }

    // §4.4: a span row; its rule is built once §5.5 has found the spanService its service names.
    private static SpanRow SpanOf(Dictionary<string, JsonElement> fields, string where, List<string> errors)
    {
        string? urn = Text(fields, "messageUrn", where, required: true, errors);
        string? service = Text(fields, "service", where, required: false, errors);
        string? label = Text(fields, "label", where, required: true, errors);
        string? why = Text(fields, "why", where, required: true, errors);

        if (urn is not null && !urn.StartsWith("urn:", StringComparison.Ordinal))
        {
            errors.Add($"{where}.messageUrn '{urn}' does not start with 'urn:'.");
        }

        return new SpanRow(urn ?? "", service, label ?? "", why ?? "");
    }

    // §4.6 and §5.1: a process row. Its read is a path whose one braced segment is the whole segment {id}, and
    // whose other segments are unreserved characters with no dot, so the path sent is the one named and climbs out
    // of nothing.
    private static ManifestProcess ProcessOf(Dictionary<string, JsonElement> fields, string where, List<string> errors)
    {
        string? name = Text(fields, "name", where, required: true, errors);
        string? service = Text(fields, "service", where, required: true, errors);
        string? read = Text(fields, "read", where, required: true, errors);
        string? key = Text(fields, "key", where, required: true, errors);
        string? owner = Text(fields, "owner", where, required: true, errors);

        if (name is not null && !ProcessName().IsMatch(name))
        {
            errors.Add($"{where}.name '{name}' is not letters, digits, '.', '_' and '-'.");
        }

        if (key is not null && key != OrderKey)
        {
            errors.Add($"{where}.key '{key}' is not '{OrderKey}', the one id a screen holds for an instance.");
        }

        if (read is not null && ReadFault(read) is { } fault)
        {
            errors.Add($"{where}.read '{read}' {fault}.");
        }

        return new ManifestProcess(name ?? "", service ?? "", read ?? "", key ?? "", owner ?? "");

        static string? ReadFault(string read)
        {
            if (!read.StartsWith('/'))
            {
                return "does not start with '/'";
            }

            if (read.IndexOfAny(['?', '#', '%']) >= 0)
            {
                return "has a query, a fragment or a percent sign";
            }

            string[] segments = read[1..].Split('/');

            if (segments.Count(s => s == ManifestProcess.IdSegment) != 1)
            {
                return $"does not have exactly one whole segment {ManifestProcess.IdSegment}";
            }

            return segments.FirstOrDefault(s => s != ManifestProcess.IdSegment && !ReadSegment().IsMatch(s)) is { } bad
                ? $"has the segment '{bad}', which is not letters, digits, '_', '~' and '-'"
                : null;
        }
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
            HashSet<string> host = [.. PlatformServices.All.Select(of).OfType<string>()];
            HashSet<string> seen = [];

            // A name is also a probe row's and an operation group's, so the host's own rows and groups are taken.
            if (field == "name")
            {
                host.UnionWith(PlatformProbe.Surfaces.Select(s => s.Name));
                host.UnionWith(CuratedOperations.All(new AdminOptions()).Select(o => o.Source));
            }

            foreach (string value in services.Select(of).OfType<string>())
            {
                if (host.Contains(value))
                {
                    errors.Add($"{field} '{value}' is already the host's; a manifest adds services and changes none.");
                }
                else if (!seen.Add(value))
                {
                    errors.Add($"{field} '{value}' is named twice; a manifest gives each service its own.");
                }
            }
        }
    }

    // §5.4: a queue the platform names, its parked twins included, or another row has, is a clash.
    private static void AdditiveQueues(List<PlatformQueue> queues, List<string> errors)
    {
        HashSet<string> seen = [];

        foreach (PlatformQueue queue in queues)
        {
            if (StackServices.Platform.QueueOf(queue.Name) is not null)
            {
                errors.Add($"Queue '{queue.Name}' is already the host's; a manifest adds queues and changes none.");
            }
            else if (!seen.Add(queue.Name))
            {
                errors.Add($"Queue '{queue.Name}' is named twice; a manifest names each queue once.");
            }
        }
    }

    // §5.4: a route overlapping a platform row, or an earlier manifest row, for a method both take is a clash. Placed
    // after the platform's, a manifest row that overlaps none leaves every platform path the policy it has today.
    private static void AdditiveRoutes(List<(string? Method, string Prefix, string Policy)> routes, List<string> errors)
    {
        List<(string? Method, string Prefix, string Policy)> placed = [.. GatewayRoutes.Routes];
        int platform = placed.Count;

        foreach ((string? Method, string Prefix, string Policy) route in routes)
        {
            int at = placed.FindIndex(r => Overlaps(r, route));

            if (at >= 0)
            {
                errors.Add($"Route {route.Method ?? "ANY"} {route.Prefix} overlaps {placed[at].Method ?? "ANY"} "
                    + (at < platform
                        ? $"{placed[at].Prefix}, already the host's; a manifest adds routes and changes none."
                        : $"{placed[at].Prefix}, another row of this manifest; one path takes one route."));
            }

            placed.Add(route);
        }

        static bool Overlaps((string? Method, string Prefix, string) a, (string? Method, string Prefix, string) b) =>
            (a.Method is null || b.Method is null || a.Method == b.Method)
            && (GatewayRoutes.Matches(a.Prefix, b.Prefix) || GatewayRoutes.Matches(b.Prefix, a.Prefix));
    }

    // §5.4: a URN a labelled platform row takes is a clash, the platform's labels matching first; so is one another
    // row has, unless the two name two services, each row then taking its own service's spans alone.
    private static void AdditiveSpans(List<SpanRow> spans, List<string> errors)
    {
        List<SpanRow> placed = [];

        foreach (SpanRow span in spans)
        {
            if (SpanRecogniser.PlatformLabels(span.Urn))
            {
                errors.Add($"Span '{span.Urn}' is already the host's; a manifest adds span labels and changes none.");
            }
            else if (placed.Any(p => p.Urn == span.Urn
                && (p.Service is null || span.Service is null || p.Service == span.Service)))
            {
                errors.Add($"Span '{span.Urn}' is labelled twice; a manifest labels a contract once for each service.");
            }

            placed.Add(span);
        }
    }

    // §5.4: a process name another row has is a clash. The platform's process is no row, so no platform name is
    // checked.
    private static void AdditiveProcesses(List<ManifestProcess> processes, List<string> errors)
    {
        HashSet<string> seen = new(StringComparer.Ordinal);

        foreach (ManifestProcess process in processes.Where(p => !seen.Add(p.Name)))
        {
            errors.Add($"Process '{process.Name}' is named twice; a manifest names each process once.");
        }
    }

    // §5.5: a process's service is a manifest service with a url, and its read falls under that service's gateway
    // prefix where it has one, and is a GET no platform route takes first, so the gateway routes the read to that
    // service and to no platform one.
    private static void ConsistentProcesses(
        List<PlatformService> services,
        List<ManifestProcess> processes,
        List<string> errors)
    {
        foreach (ManifestProcess process in processes)
        {
            if (services.FirstOrDefault(s => s.Name == process.Service) is not { } service)
            {
                errors.Add($"Process '{process.Name}' names the service '{process.Service}', "
                    + "which is no service of this manifest.");
            }
            else if (service.Url is null)
            {
                errors.Add($"Process '{process.Name}' names the service '{process.Service}', "
                    + "which has no url to send its read to.");
            }
            else if (service.GatewayPrefix is { } prefix && !GatewayRoutes.Matches(prefix, process.Read))
            {
                errors.Add($"Process '{process.Name}' read '{process.Read}' is not under "
                    + $"'{service.Name}' gatewayPrefix '{prefix}'.");
            }
            else if (service.GatewayPrefix is not null
                && GatewayRoutes.PolicyFor("GET", process.Read, GatewayRoutes.Routes) != GatewayRoutes.NoRoute)
            {
                errors.Add($"Process '{process.Name}' read '{process.Read}' is a GET a platform route takes first.");
            }
        }
    }

    // §5.5: a span's service is a manifest service, and one whose spans carry a service.name to match on.
    private static void ConsistentSpans(List<PlatformService> services, List<SpanRow> spans, List<string> errors)
    {
        foreach (SpanRow span in spans.Where(s => s.Service is not null))
        {
            if (services.FirstOrDefault(s => s.Name == span.Service) is not { } service)
            {
                errors.Add(
                    $"Span '{span.Urn}' names the service '{span.Service}', which is no service of this manifest.");
            }
            else if (service.SpanService is null)
            {
                errors.Add($"Span '{span.Urn}' names the service '{span.Service}', which has no spanService.");
            }
        }
    }

    // §5.5: a queue names a manifest service, and a service's gateway prefix is one of the manifest's own routes.
    private static void Consistent(
        List<PlatformService> services,
        List<PlatformQueue> queues,
        List<(string? Method, string Prefix, string Policy)> routes,
        HashSet<string> failedRoutes,
        List<string> errors)
    {
        foreach (PlatformQueue queue in queues.Where(q => services.All(s => s.Name != q.Service)))
        {
            errors.Add(
                $"Queue '{queue.Name}' names the service '{queue.Service}', which is no service of this manifest.");
        }

        foreach (PlatformService service in services.Where(
            s => s.GatewayPrefix is { } prefix
                && !failedRoutes.Contains(prefix)
                && routes.All(r => r.Prefix != prefix)))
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
        JsonElement element,
        string where,
        string[] allowed,
        List<string> errors)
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
        Dictionary<string, JsonElement> fields,
        string key,
        string where,
        bool required,
        List<string> errors,
        int max = MaxString)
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

        if (text.Length == 0 || text.Length > max)
        {
            errors.Add($"{where}.{key} is {text.Length} characters; it takes 1 to {max}.");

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
            LogLoaded(
                logger,
                load.Path,
                load.Services.Count,
                load.Queues.Count,
                load.Routes.Count,
                load.Spans.Count,
                load.ComposeFiles.Count,
                load.Processes.Count,
                load.Scenarios.Count);

            foreach (ManifestScenario scenario in load.Scenarios.Where(s => s.Errors.Count > 0))
            {
                LogScenarioRefused(logger, load.Path, scenario.Name, string.Join(" ", scenario.Errors));
            }
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The service manifest {Path} was refused; the console runs on the platform's alone: {Errors}")]
    private static partial void LogRefused(ILogger logger, string? path, string errors);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "The service manifest {Path} added {Services} services, {Queues} queues, {Routes} routes, "
            + "{Spans} span labels, {ComposeFiles} Compose files, {Processes} processes and {Scenarios} scenarios")]
    private static partial void LogLoaded(
        ILogger logger,
        string? path,
        int services,
        int queues,
        int routes,
        int spans,
        int composeFiles,
        int processes,
        int scenarios);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The service manifest {Path} has the scenario {Scenario}, which cannot be run: {Errors}")]
    private static partial void LogScenarioRefused(ILogger logger, string? path, string? scenario, string errors);

    [GeneratedRegex(@"^[a-z][a-z0-9-]*\z")]
    private static partial Regex Identifier();

    [GeneratedRegex(@"^[A-Za-z0-9._:-]+\z")]
    private static partial Regex QueueName();

    [GeneratedRegex(@"^[A-Za-z0-9._-]+\z")]
    private static partial Regex ProcessName();

    [GeneratedRegex(@"^[A-Za-z0-9_~-]+\z")]
    private static partial Regex ReadSegment();

    // A span row as written; its service is a manifest service's name, not yet the service.name it stands for.
    private sealed record SpanRow(string Urn, string? Service, string Label, string Why);
}
