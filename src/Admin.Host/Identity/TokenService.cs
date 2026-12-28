using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Admin.Host.Config;
using Admin.Host.Jobs;
using Microsoft.Extensions.Options;

namespace Admin.Host.Identity;

/// <summary>Who a request is sent as: no username is anonymous; a username alone is looked up in <c>Admin:Users</c>.</summary>
public sealed record IdentityRequest(string? Username, string? Password);

public abstract record TokenOutcome;

public sealed record TokenIssued(string Username, string AccessToken, DateTimeOffset ExpiresAt, JsonElement Claims) : TokenOutcome;

/// <summary>Keycloak answered with a non-success status; its body is passed through untouched (spec §9).</summary>
public sealed record TokenRejected(int Status, string Body, string? ContentType) : TokenOutcome;

public sealed record KeycloakUnreachable(string Error) : TokenOutcome;

public sealed record UnknownUser(string Username) : TokenOutcome;

/// <summary>
/// The password grant for client <c>Admin:ClientId</c>, as run-locally.md's "Mint a token" does (spec §5.6). A token is
/// reused until 30 seconds before expiry, unless <see cref="ForgetAfter"/> or <see cref="Forget"/> drops it first, and
/// then re-minted, never refreshed.
/// </summary>
public sealed class TokenService(HttpClient http, IOptions<AdminOptions> options, TimeProvider time)
{
    internal static readonly TimeSpan ReuseMargin = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan GrantTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Keys the cache by password without keeping one: the host is no credential store, so a custom password must not outlive its request.</summary>
    private readonly byte[] passwordKey = RandomNumberGenerator.GetBytes(32);

    private readonly ConcurrentDictionary<(string Username, string PasswordDigest), TokenIssued> cache = new();

    /// <summary>How many tokens are held; for tests.</summary>
    internal int CachedCount => cache.Count;

    public async Task<TokenOutcome?> ForAsync(IdentityRequest? identity, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(identity?.Username))
        {
            return null;
        }

        string? password = identity.Password
            ?? RealmUsers.Of(options.Value).FirstOrDefault(u => u.Username == identity.Username)?.Password;

        return password is null
            ? new UnknownUser(identity.Username)
            : await GetAsync(identity.Username, password, cancellationToken);
    }

    /// <summary>
    /// The unexpired token this host holds for the identity, without minting one: what the token clock reads. Null
    /// for anonymous, an unknown user, a token never minted or one already expired.
    /// </summary>
    public TokenIssued? Held(IdentityRequest? identity)
    {
        if (string.IsNullOrEmpty(identity?.Username))
        {
            return null;
        }

        string? password = identity.Password
            ?? RealmUsers.Of(options.Value).FirstOrDefault(u => u.Username == identity.Username)?.Password;

        return password is not null
            && cache.TryGetValue((identity.Username, Digest(password)), out TokenIssued? held)
            && time.GetUtcNow() < held.ExpiresAt
                ? held
                : null;
    }

    /// <summary>
    /// Drops every token once <paramref name="job"/> ends, however it ended: a Keycloak container made anew signs with
    /// new keys, so each token held is a 401 until it expires. Returns the job, for a start that hands it on.
    /// </summary>
    public Job ForgetAfter(Job job)
    {
        _ = job.Completion.ContinueWith(
            _ => cache.Clear(),
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default);

        return job;
    }

    /// <summary>Drops a token the platform answered 401 to, so the next request mints another.</summary>
    public void Forget(string accessToken)
    {
        foreach (KeyValuePair<(string, string), TokenIssued> entry
            in cache.Where(e => e.Value.AccessToken == accessToken))
        {
            cache.TryRemove(entry);
        }
    }

    /// <summary>When a held token stops being reused and the next call mints another: the one "near expiry" there is.</summary>
    public static DateTimeOffset RenewsAt(TokenIssued token) => token.ExpiresAt - ReuseMargin;

    public async Task<TokenOutcome> GetAsync(string username, string password, CancellationToken cancellationToken)
    {
        if (cache.TryGetValue((username, Digest(password)), out TokenIssued? cached) && time.GetUtcNow() < cached.ExpiresAt - ReuseMargin)
        {
            return cached;
        }

        AdminOptions o = options.Value;
        string url = $"{o.KeycloakUrl.TrimEnd('/')}/realms/{Uri.EscapeDataString(o.Realm)}/protocol/openid-connect/token";

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return new KeycloakUnreachable($"Admin:KeycloakUrl '{o.KeycloakUrl}' is not an absolute http(s) URL.");
        }

        using FormUrlEncodedContent form = new(
        [
            new("grant_type", "password"),
            new("client_id", o.ClientId),
            new("username", username),
            new("password", password),
        ]);

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(GrantTimeout);
        DateTimeOffset requestedAt = time.GetUtcNow();

        try
        {
            using HttpResponseMessage response = await http.PostAsync(uri, form, timeout.Token);
            string body = await response.Content.ReadAsStringAsync(timeout.Token);

            if (!response.IsSuccessStatusCode)
            {
                return new TokenRejected(
                    (int)response.StatusCode,
                    body,
                    response.Content.Headers.ContentType?.ToString());
            }

            using JsonDocument document = JsonDocument.Parse(body);
            string accessToken = document.RootElement.GetProperty("access_token").GetString()
                ?? throw new FormatException("access_token is null.");
            int expiresIn = document.RootElement.GetProperty("expires_in").GetInt32();
            TokenIssued issued = new(
                username,
                accessToken,
                requestedAt.AddSeconds(expiresIn),
                JwtPayload.Decode(accessToken));
            DropExpired();
            cache[(username, Digest(password))] = issued;

            return issued;
        }
        catch (HttpRequestException e)
        {
            return new KeycloakUnreachable(e.Message);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new KeycloakUnreachable($"No answer within {GrantTimeout.TotalSeconds:0} s.");
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return new KeycloakUnreachable($"Keycloak answered with a body that is not a token response: {e.Message}");
        }
    }

    // An expired entry goes at the next mint, whoever it is for, so such entries do not accumulate. Removed as a pair:
    // an entry another call has just replaced stays.
    private void DropExpired()
    {
        DateTimeOffset now = time.GetUtcNow();

        foreach (KeyValuePair<(string, string), TokenIssued> entry in cache.Where(e => e.Value.ExpiresAt <= now))
        {
            cache.TryRemove(entry);
        }
    }

    private string Digest(string password) => Convert.ToHexString(HMACSHA256.HashData(
        passwordKey,
        Encoding.UTF8.GetBytes(password)));
}
