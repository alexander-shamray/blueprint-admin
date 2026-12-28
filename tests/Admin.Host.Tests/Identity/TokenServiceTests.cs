using System.Buffers.Text;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Admin.Host.Config;
using Admin.Host.Identity;
using Admin.Host.Jobs;
using Admin.Host.Tests.TestSupport;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Shouldly;

namespace Admin.Host.Tests.Identity;

public sealed class TokenServiceTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 9, 15, 8, 0, 0, TimeSpan.Zero));

    internal static string Jwt(string payloadJson) =>
        $"{Base64Url.EncodeToString(Encoding.UTF8.GetBytes("""{"alg":"none"}"""))}.{Base64Url.EncodeToString(Encoding.UTF8.GetBytes(payloadJson))}.sig";

    private static HttpResponseMessage Granted(string username, int expiresIn = 300) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            $$"""{"access_token":"{{Jwt($$"""{"preferred_username":"{{username}}","permission":["catalog:write"]}""")}}","expires_in":{{expiresIn}},"token_type":"Bearer"}""",
            Encoding.UTF8,
            "application/json"),
    };

    private TokenService Service(ScriptedHandler handler, AdminOptions? options = null) =>
        new(new HttpClient(handler), Options.Create(options ?? new AdminOptions()), time);

    [Fact]
    public async Task A_grant_posts_the_password_form_to_the_realm_token_endpoint_and_decodes_the_claims()
    {
        ScriptedHandler handler = new(_ => Granted("demo"));

        TokenOutcome outcome = await Service(handler).GetAsync("demo", "demo", Token);

        TokenIssued issued = outcome.ShouldBeOfType<TokenIssued>();
        issued.Username.ShouldBe("demo");
        issued.ExpiresAt.ShouldBe(time.GetUtcNow().AddSeconds(300));
        issued.Claims.GetProperty("permission")[0].GetString().ShouldBe("catalog:write");
        (HttpRequestMessage request, string? body) = handler.Requests.ShouldHaveSingleItem();
        request.Method.ShouldBe(HttpMethod.Post);
        request.RequestUri!.ToString().ShouldBe("http://localhost:8080/realms/commerce/protocol/openid-connect/token");
        body.ShouldBe("grant_type=password&client_id=web-app&username=demo&password=demo");
    }

    [Fact]
    public async Task A_token_is_reused_until_thirty_seconds_before_it_expires()
    {
        ScriptedHandler handler = new(_ => Granted("demo"));
        TokenService service = Service(handler);

        await service.GetAsync("demo", "demo", Token);
        time.Advance(TimeSpan.FromSeconds(269));
        await service.GetAsync("demo", "demo", Token);
        handler.Requests.Count.ShouldBe(1);

        time.Advance(TimeSpan.FromSeconds(1));
        await service.GetAsync("demo", "demo", Token);
        handler.Requests.Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_different_password_for_the_same_user_is_not_served_from_the_cache()
    {
        ScriptedHandler handler = new(_ => Granted("demo"));
        TokenService service = Service(handler);

        await service.GetAsync("demo", "demo", Token);
        await service.GetAsync("demo", "other", Token);

        handler.Requests.Count.ShouldBe(2);
    }

    /// <summary>The token clock's read: it answers from the cache and never asks Keycloak, whatever it is asked for.</summary>
    [Fact]
    public async Task Held_mints_nothing_and_answers_only_a_token_already_held_and_unexpired()
    {
        ScriptedHandler handler = new(_ => Granted("demo"));
        TokenService service = Service(handler);

        service.Held(new IdentityRequest("demo", null)).ShouldBeNull();
        service.Held(new IdentityRequest("demo", "a-custom-secret")).ShouldBeNull();
        service.Held(new IdentityRequest(null, null)).ShouldBeNull();
        handler.Requests.ShouldBeEmpty();

        await service.GetAsync("demo", "demo", Token);
        TokenIssued held = service.Held(new IdentityRequest("demo", null)).ShouldNotBeNull();

        // With demo's token in the cache, a custom password still finds nothing: the read keys on the password supplied.
        service.Held(new IdentityRequest("demo", "a-custom-secret")).ShouldBeNull();
        service.Held(new IdentityRequest("other", null)).ShouldBeNull();
        TokenService.RenewsAt(held).ShouldBe(held.ExpiresAt - TokenService.ReuseMargin);

        time.Advance(TimeSpan.FromSeconds(300));
        service.Held(new IdentityRequest("demo", null)).ShouldBeNull();
        handler.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_mint_drops_every_expired_token_and_keeps_the_ones_still_held()
    {
        TokenService service = Service(new ScriptedHandler(_ => Granted("demo")));
        await service.GetAsync("demo", "sent-once", Token);
        time.Advance(TimeSpan.FromSeconds(200));
        await service.GetAsync("demo", "still-held", Token);
        time.Advance(TimeSpan.FromSeconds(100));

        await service.GetAsync("demo", "demo", Token);

        service.CachedCount.ShouldBe(2);
        service.Held(new IdentityRequest("demo", "still-held")).ShouldNotBeNull();
        service.Held(new IdentityRequest("demo", "demo")).ShouldNotBeNull();
    }

    [Fact]
    public async Task Forget_drops_the_refused_token_alone_and_the_next_call_mints_another()
    {
        Queue<string> users = new(["demo", "browser", "demo"]);
        ScriptedHandler handler = new(_ => Granted(users.Dequeue()));
        TokenService service = Service(handler);
        TokenIssued refused = (await service.GetAsync("demo", "demo", Token)).ShouldBeOfType<TokenIssued>();
        await service.GetAsync("browser", "browser", Token);

        service.Forget(refused.AccessToken);

        service.Held(new IdentityRequest("demo", null)).ShouldBeNull();
        service.Held(new IdentityRequest("browser", null)).ShouldNotBeNull();
        await service.GetAsync("demo", "demo", Token);
        handler.Requests.Count.ShouldBe(3);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task ForgetAfter_drops_every_token_once_the_job_ends_however_it_ended_and_none_before(int exitCode)
    {
        TokenService service = Service(new ScriptedHandler(_ => Granted("demo")));
        await service.GetAsync("demo", "demo", Token);
        Job job = new("j", new ProcessSpec("docker", ["compose", "down"], "/work"), time);

        service.ForgetAfter(job).ShouldBeSameAs(job);
        service.CachedCount.ShouldBe(1);
        job.MarkExited(exitCode);

        SpinWait.SpinUntil(() => service.CachedCount == 0, TimeSpan.FromSeconds(10)).ShouldBeTrue();
    }

    [Fact]
    public async Task A_cached_grant_does_not_keep_the_password_it_was_minted_with()
    {
        TokenService service = Service(new ScriptedHandler(_ => Granted("demo")));

        await service.GetAsync("demo", "a-custom-secret", Token);

        object cache = typeof(TokenService).GetField("cache", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(service)!;
        ((System.Collections.IEnumerable)cache).Cast<object>().ShouldHaveSingleItem().ToString()!.ShouldNotContain("a-custom-secret");
    }

    [Fact]
    public async Task A_refused_grant_returns_keycloaks_status_and_body_as_is()
    {
        const string Refusal = """{"error":"invalid_grant","error_description":"Invalid user credentials"}""";
        ScriptedHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent(Refusal, Encoding.UTF8, "application/json"),
        });

        TokenOutcome outcome = await Service(handler).GetAsync("demo", "wrong", Token);

        TokenRejected rejected = outcome.ShouldBeOfType<TokenRejected>();
        rejected.Status.ShouldBe(401);
        rejected.Body.ShouldBe(Refusal);
        rejected.ContentType.ShouldNotBeNull().ShouldStartWith("application/json");
    }

    [Fact]
    public async Task A_refused_grant_is_not_cached()
    {
        int calls = 0;
        ScriptedHandler handler = new(_ => ++calls == 1 ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : Granted("demo"));
        TokenService service = Service(handler);

        await service.GetAsync("demo", "demo", Token);

        (await service.GetAsync("demo", "demo", Token)).ShouldBeOfType<TokenIssued>();
    }

    [Fact]
    public async Task Keycloak_not_answering_is_unreachable_not_an_exception()
    {
        ScriptedHandler handler = new(_ => throw new HttpRequestException("Connection refused"));

        TokenOutcome outcome = await Service(handler).GetAsync("demo", "demo", Token);

        outcome.ShouldBeOfType<KeycloakUnreachable>().Error.ShouldContain("Connection refused");
    }

    [Fact]
    public async Task A_token_response_with_a_null_access_token_is_unreachable_not_an_exception()
    {
        ScriptedHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"access_token":null,"expires_in":300}""", Encoding.UTF8, "application/json"),
        });

        TokenOutcome outcome = await Service(handler).GetAsync("demo", "demo", Token);

        outcome.ShouldBeOfType<KeycloakUnreachable>().Error.ShouldContain("not a token response");
    }

    [Fact]
    public async Task A_malformed_keycloak_url_is_unreachable()
    {
        ScriptedHandler handler = new(_ => Granted("demo"));

        TokenOutcome outcome = await Service(handler, new AdminOptions { KeycloakUrl = "localhost:8080" }).GetAsync(
            "demo",
            "demo",
            Token);

        outcome.ShouldBeOfType<KeycloakUnreachable>();
        handler.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task No_username_is_anonymous_and_mints_nothing()
    {
        ScriptedHandler handler = new(_ => Granted("demo"));

        (await Service(handler).ForAsync(null, Token)).ShouldBeNull();
        (await Service(handler).ForAsync(new IdentityRequest("", null), Token)).ShouldBeNull();
        handler.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_named_user_without_a_password_uses_the_configured_password()
    {
        ScriptedHandler handler = new(_ => Granted("browser"));

        await Service(handler).ForAsync(new IdentityRequest("browser", null), Token);

        handler.Requests.ShouldHaveSingleItem().Body.ShouldBe("grant_type=password&client_id=web-app&username=browser&password=browser");
    }

    [Fact]
    public async Task An_unconfigured_user_without_a_password_is_unknown()
    {
        ScriptedHandler handler = new(_ => Granted("nobody"));

        (await Service(handler).ForAsync(new IdentityRequest("nobody", null), Token)).ShouldBeOfType<UnknownUser>().Username.ShouldBe("nobody");
        handler.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_custom_identity_sends_the_given_password()
    {
        ScriptedHandler handler = new(_ => Granted("alice"));

        await Service(handler).ForAsync(new IdentityRequest("alice", "s3cret"), Token);

        handler.Requests.ShouldHaveSingleItem().Body.ShouldBe("grant_type=password&client_id=web-app&username=alice&password=s3cret");
    }

    [Fact]
    public void Configured_users_replace_the_defaults()
    {
        RealmUsers.Of(new AdminOptions()).Select(u => u.Username).ShouldBe(["demo", "browser", "privacy"]);
        RealmUsers.Of(new AdminOptions { Users = [new RealmUser { Username = "ops", Password = "x" }] }).Select(u => u.Username).ShouldBe(["ops"]);
    }

    [Fact]
    public void A_token_that_is_not_three_base64url_parts_is_a_format_error()
    {
        Should.Throw<FormatException>(() => JwtPayload.Decode("not-a-jwt"));
        JwtPayload.Decode(Jwt("""{"a":1}""")).GetProperty("a").GetInt32().ShouldBe(1);
    }
}
