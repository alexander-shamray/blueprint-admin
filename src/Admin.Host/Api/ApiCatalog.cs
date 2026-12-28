using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Admin.Host.Config;
using Admin.Host.Identity;
using Microsoft.Extensions.Options;

namespace Admin.Host.Api;

/// <summary>
/// The API screen's operation tree (spec §5.7): Catalog's, Ordering's, Inventory's and Payments' OpenAPI documents, which
/// need a token (the services' fallback authorization policy), rebased onto the gateway, then the
/// curated operations. Cached until reloaded; a service that stops answering keeps its last
/// operations, marked unavailable, rather than vanishing from the tree.
/// </summary>
public sealed class ApiCatalog(
    HttpClient http,
    TokenService tokens,
    IOptions<AdminOptions> options,
    OpenApiBaselines baselines,
    StackServices? services = null) : IDisposable
{
    private static readonly TimeSpan DocumentTimeout = TimeSpan.FromSeconds(10);

    private readonly StackServices stack = services ?? StackServices.Platform;

    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<string, IReadOnlyList<ApiOperation>> lastGood = [];

    /// <summary>
    /// Each service's last fetched document, which is what accepting a baseline keeps. Concurrent because the
    /// document loads of one catalog load write it from parallel continuations.
    /// </summary>
    private readonly ConcurrentDictionary<string, string> lastDocument = new(StringComparer.Ordinal);
    private ApiCatalogView? current;

    public void Dispose() => gate.Dispose();

    public async Task<ApiCatalogView> GetAsync(CancellationToken cancellationToken) =>
        current ?? await LoadCatalogAsync(force: false, cancellationToken);

    public Task<ApiCatalogView> ReloadAsync(CancellationToken cancellationToken) => LoadCatalogAsync(
        force: true,
        cancellationToken);

    /// <summary>
    /// Makes the document last fetched for <paramref name="service"/> its baseline, then reloads, if it is still the
    /// one whose changes the caller was shown (<see cref="OpenApiChanges.Document"/>). The name is checked against what
    /// was fetched, so it never reaches a file path unless it is one of this catalog's own services.
    /// </summary>
    public async Task<AcceptResult> AcceptAsync(string service, string? shown, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);

        try
        {
            if (!lastDocument.TryGetValue(service, out string? document))
            {
                return new(AcceptOutcome.NoDocument, null, null);
            }

            if (shown != HashOf(document))
            {
                return new(AcceptOutcome.Moved, null, null);
            }

            if (baselines.Accept(service, document) is string error)
            {
                return new(AcceptOutcome.NotWritten, null, error);
            }
        }
        finally
        {
            gate.Release();
        }

        return new(AcceptOutcome.Accepted, await ReloadAsync(cancellationToken), null);
    }

    private static string HashOf(string document) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(document)));

    private async Task<ApiCatalogView> LoadCatalogAsync(bool force, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);

        try
        {
            // First reads that queued behind a load take its result rather than loading again.
            if (!force && current is not null)
            {
                return current;
            }

            AdminOptions o = options.Value;
            // A service the gateway does not front, one with no gateway prefix, is sent to directly.
            (string Name, string BaseUrl, bool Direct)[] services =
                [.. stack.WithOpenApi.Select(s => (s.Name, s.Url!(o), s.GatewayPrefix is null))];

            // One grant for every document: concurrent loads would each miss the empty cache and mint once apiece.
            (string? bearer, string? tokenError) = await BearerAsync(o, cancellationToken);
            (ApiSource Source, IReadOnlyList<ApiOperation>? Operations)[] loads =
                await Task.WhenAll(services.Select(s => LoadAsync(s, o, bearer, tokenError, cancellationToken)));
            List<ApiOperation> operations = [];

            foreach ((ApiSource source, IReadOnlyList<ApiOperation>? loaded) in loads)
            {
                if (loaded is not null)
                {
                    lastGood[source.Name] = loaded;
                }

                if (lastGood.TryGetValue(source.Name, out IReadOnlyList<ApiOperation>? known))
                {
                    operations.AddRange(source.Available ? known : known.Select(op => op with { Available = false }));
                }
            }

            operations.AddRange(CuratedOperations.All(o, stack));
            current = new ApiCatalogView([.. loads.Select(l => l.Source)], operations);

            return current;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>A token for the realm user named demo, else the first configured user; or why there is none.</summary>
    private async Task<(string? Bearer, string? Error)> BearerAsync(AdminOptions o, CancellationToken cancellationToken)
    {
        IReadOnlyList<RealmUser> users = RealmUsers.Of(o);
        RealmUser? user = users.FirstOrDefault(u => u.Username == "demo") ?? (users.Count > 0 ? users[0] : null);

        if (user is null)
        {
            return (null, "No realm user is configured to fetch the document with.");
        }

        return await tokens.GetAsync(user.Username, user.Password, cancellationToken) switch
        {
            TokenIssued issued => (issued.AccessToken, null),
            TokenRejected rejected => (null, $"The token request for {user.Username} answered {rejected.Status}."),
            KeycloakUnreachable unreachable => (null, $"Keycloak did not answer: {unreachable.Error}"),
            _ => (null, $"No token for {user.Username}."),
        };
    }

    private async Task<(ApiSource, IReadOnlyList<ApiOperation>?)> LoadAsync(
        (string Name, string BaseUrl, bool Direct) service,
        AdminOptions o,
        string? bearer,
        string? tokenError,
        CancellationToken cancellationToken)
    {
        (string name, string baseUrl, bool direct) = service;
        string documentUrl = baseUrl.TrimEnd('/') + "/openapi/v1.json";
        (ApiSource, IReadOnlyList<ApiOperation>?) Unavailable(string error) => (
            new ApiSource(name, documentUrl, false, error),
            null);

        if (!Uri.TryCreate(documentUrl, UriKind.Absolute, out Uri? uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return Unavailable($"{documentUrl} is not an absolute http(s) URL.");
        }

        if (bearer is null)
        {
            return Unavailable(tokenError ?? "No token.");
        }

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(DocumentTimeout);

        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, uri);
            request.Headers.Authorization = new("Bearer", bearer);
            using HttpResponseMessage response = await http.SendAsync(request, timeout.Token);

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                tokens.Forget(bearer);
            }

            if (!response.IsSuccessStatusCode)
            {
                return Unavailable($"{documentUrl} answered {(int)response.StatusCode}.");
            }

            string text = await response.Content.ReadAsStringAsync(timeout.Token);
            using JsonDocument document = JsonDocument.Parse(text);
            IReadOnlyList<ApiOperation> operations =
                OpenApiReader.Read(name, document.RootElement, o.GatewayUrl, stack, direct ? baseUrl : null);

            // Only a document the reader accepted is kept or compared: one it refused is the error above, not a contract.
            lastDocument[name] = text;

            return (
                new ApiSource(
                    name,
                    documentUrl,
                    true,
                    null,
                    baselines.Compare(name, text) with { Document = HashOf(text) }),
                operations);
        }
        catch (HttpRequestException e)
        {
            return Unavailable(e.Message);
        }
        catch (JsonException e)
        {
            return Unavailable($"{documentUrl} is not JSON: {e.Message}");
        }
        catch (InvalidOperationException e)
        {
            // JSON of the wrong shape (a path item that is a string, parameters that are not an array).
            return Unavailable($"{documentUrl} is not a readable OpenAPI document: {e.Message}");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Unavailable($"{documentUrl} did not answer within {DocumentTimeout.TotalSeconds:0} s.");
        }
    }
}

/// <summary>
/// How an accept ended; <see cref="Moved"/> is a document fetched again since its changes were shown.
/// </summary>
public enum AcceptOutcome
{
    Accepted,
    NoDocument,
    Moved,
    NotWritten,
}

/// <summary>An accept's answer: the reloaded catalog once accepted, or why the baseline could not be written.</summary>
public sealed record AcceptResult(AcceptOutcome Outcome, ApiCatalogView? View, string? Error);
