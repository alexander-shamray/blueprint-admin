using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Admin.Host.Fakes;
using Microsoft.Extensions.Primitives;

namespace Admin.Host.Security;

/// <summary>
/// The one name beside loopback the console answers to, and what it answers there (spec §8). It is read from
/// <see cref="Variable"/> and never from <c>IConfiguration</c>, whose sources include the launch directory's files.
/// </summary>
public sealed class PhoneAccess
{
    public const string Variable = "BLUEPRINT_Admin__PhoneHost";

    public const string JobStreamRoute = "/api/jobs/{id}/stream";

    /// <summary>
    /// Every <c>/api</c> route the phone may <c>GET</c>, as it is mapped. A request is judged by the route it matched,
    /// so no spelling of a path passes for another.
    /// </summary>
    public static readonly IReadOnlySet<string> Reads = new HashSet<string>(StringComparer.Ordinal)
    {
        "/api/broker/queues",
        "/api/config",
        "/api/jobs",
        "/api/jobs/{id}",
        JobStreamRoute,
        "/api/platform/map",
        "/api/stack",
        "/api/telemetry/alerts",
        "/api/telemetry/health",
        "/api/telemetry/outbox",
        "/api/trace/{correlationId}",
    };

    private const int HttpsPort = 443;

    private readonly int port;

    private PhoneAccess(string? host, int port)
    {
        Host = host;
        this.port = port;
    }

    /// <summary>The name without its port, which is what host filtering compares, or null when none is set.</summary>
    public string? Host { get; }

    private string Origin => port == HttpsPort ? $"https://{Host}" : $"https://{Host}:{port}";

    public static PhoneAccess FromEnvironment() => Parse(Environment.GetEnvironmentVariable(Variable));

    /// <summary>
    /// <c>name</c> or <c>name:port</c>, a full DNS name and nothing else: host filtering reads a <c>*</c> as a pattern,
    /// and a loopback name would put the console's own page under the phone's list.
    /// </summary>
    public static PhoneAccess Parse(string? value)
    {
        string text = value?.Trim() ?? "";

        if (text.Length == 0)
        {
            return new PhoneAccess(null, HttpsPort);
        }

        HostString host = new(text);
        bool named = text.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or ':')
            && host.Host.Contains('.')
            && !host.Host.EndsWith('.')
            && Uri.CheckHostName(host.Host) == UriHostNameType.Dns;
        bool ported = text.Length == host.Host.Length || host.Port is > 0 and <= 65535;

        return named && ported
            ? new PhoneAccess(host.Host.ToLowerInvariant(), host.Port ?? HttpsPort)
            : throw new InvalidOperationException(
                $"{Variable} must be one full DNS name, with its port when that is not {HttpsPort}, "
                + "such as console.example.ts.net.");
    }

    /// <summary>
    /// Whether the request is judged as the phone's: it names that host, or a proxy handed it on. A tailnet device
    /// chooses the <c>Host</c> it sends, but cannot keep the proxy from adding its headers (spec §8).
    /// </summary>
    public bool Covers(HttpRequest request) =>
        IsNamed(request.Host)
        || request.Headers.Keys.Any(name =>
            name.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("X-Original-", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Tailscale-", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Forwarded", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Why a request <see cref="Covers"/> takes is refused, as a sentence, or null when it is admitted.
    /// </summary>
    public string? Refusal(HttpContext context)
    {
        HttpRequest request = context.Request;

        // The Funnel header marks a request from the public internet, which no setting admits.
        if (!IsNamed(request.Host)
            || (request.Host.Port ?? HttpsPort) != port
            || !Same(request.Headers["X-Forwarded-Proto"], Uri.UriSchemeHttps)
            || request.Headers.ContainsKey("Tailscale-Funnel-Request"))
        {
            return "The console answers a request handed on to it only under the one https address set for the phone.";
        }

        // The page and its files; every route the host maps itself is under /api.
        if (!request.Path.StartsWithSegments("/api"))
        {
            return null;
        }

        if (!HttpMethods.IsGet(request.Method)
            || context.GetEndpoint() is not RouteEndpoint { RoutePattern.RawText: { } route }
            || !Reads.Contains(route))
        {
            return "The phone's address only reads, from a closed list, and this is not on it. "
                + "Use the console on the workstation.";
        }

        StringValues site = request.Headers["Sec-Fetch-Site"];
        StringValues origin = request.Headers.Origin;

        return (site.Count > 0 && !Same(site, "same-origin")) || (origin.Count > 0 && !Same(origin, Origin))
            ? "The console's API answers its own page, not another site or an opened address."
            : null;
    }

    /// <summary>
    /// Runs an admitted read and passes its whole answer through <paramref name="redact"/> (spec §8). A job's stream
    /// has no end to wait for, so its endpoint redacts each event.
    /// </summary>
    public static async Task RedactedAsync(HttpContext context, RequestDelegate next, Func<string, string> redact)
    {
        if (!context.Request.Path.StartsWithSegments("/api")
            || context.GetEndpoint() is RouteEndpoint { RoutePattern.RawText: JobStreamRoute })
        {
            await next(context);

            return;
        }

        Stream body = context.Response.Body;
        using MemoryStream held = new();
        context.Response.Body = held;

        try
        {
            await next(context);
        }
        finally
        {
            context.Response.Body = body;
        }

        if (held.Length > 0)
        {
            string json = Encoding.UTF8.GetString(held.GetBuffer(), 0, (int)held.Length);
            byte[] answer = Encoding.UTF8.GetBytes(RedactJson(json, redact));
            context.Response.ContentLength = answer.Length;
            await body.WriteAsync(answer, context.RequestAborted);
        }
    }

    /// <summary>
    /// The document with each string in it redacted, and what a credential's key holds dropped whole. Never the
    /// document's own text: a rule that reads on past an unclosed quote would take the JSON after it.
    /// </summary>
    public static string RedactJson(string json, Func<string, string> redact)
    {
        return Redacted(JsonNode.Parse(json))?.ToJsonString() ?? "null";

        JsonNode? Redacted(JsonNode? node) => node switch
        {
            JsonObject o => new JsonObject(o.Select(p => KeyValuePair.Create(
                p.Key,
                p.Value is not null && NamesCredential(p.Key) ? FixtureScrubber.Scrubbed : Redacted(p.Value)))),
            JsonArray a => new JsonArray([.. a.Select(Redacted)]),
            JsonValue v when v.GetValueKind() == JsonValueKind.String => redact(v.GetValue<string>()),
            _ => node?.DeepClone(),
        };
    }

    // A telemetry attribute's key is dotted, and the scrubber's rules read a key with no dot in it.
    private static bool NamesCredential(string key) =>
        FixtureScrubber.Findings($"\"{key[(key.LastIndexOf('.') + 1)..]}\":\"x\"").Count > 0;

    private bool IsNamed(HostString host) => Host is not null && Same(host.Host, Host);

    private static bool Same(StringValues sent, string expected) =>
        string.Equals(sent.ToString(), expected, StringComparison.OrdinalIgnoreCase);
}
