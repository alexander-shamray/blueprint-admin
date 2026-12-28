using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Host.Identity;
using Admin.Host.Tests.TestSupport;
using Shouldly;

namespace Admin.Host.Tests.Identity;

public sealed class IdentityEndpointTests(AdminHostFactory factory) : IClassFixture<AdminHostFactory>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly HttpClient client = factory.CreateClient();

    [Fact]
    public async Task Users_lists_usernames_and_never_passwords()
    {
        string body = await client.GetStringAsync("/api/identity/users", Token);

        body.ShouldBe("""[{"username":"demo"},{"username":"browser"},{"username":"privacy"}]""");
    }

    [Fact]
    public async Task A_named_user_gets_a_token_with_its_permission_claims()
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/identity/token",
            new { username = "demo" },
            Token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonElement token = await response.Content.ReadFromJsonAsync<JsonElement>(Token);
        token.GetProperty("username").GetString().ShouldBe("demo");
        token.GetProperty("accessToken").GetString()!.Split('.').Length.ShouldBe(3);
        JsonElement permission = token.GetProperty("claims").GetProperty("permission");
        permission.EnumerateArray().Select(p => p.GetString()).ShouldBe(
        [
            "catalog:write",
            "catalog:admin",
            "orders:write",
            "orders:cancel",
            "inventory:admin",
            "payments:admin",
            "orders:saga-read",
            "orders:list",
            "orders:fulfil",
            "exchange:admin"
        ]);
    }

    [Fact]
    public async Task The_clock_reads_the_held_token_with_its_renewal_and_grants_and_never_the_token()
    {
        // A fresh host per test would hold nothing; a user only this test mints keeps the read independent.
        HttpResponseMessage minted = await client.PostAsJsonAsync(
            "/api/identity/token",
            new { username = "browser" },
            Token);
        string accessToken = (await minted.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("accessToken").GetString()!;

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/identity/clock",
            new { username = "browser" },
            Token);
        string body = await response.Content.ReadAsStringAsync(Token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        body.ShouldNotContain(accessToken);
        body.ShouldNotContain("accessToken");
        JsonElement clock = JsonDocument.Parse(body).RootElement;
        clock.GetProperty("held").GetBoolean().ShouldBeTrue();
        DateTimeOffset expiresAt = clock.GetProperty("expiresAt").GetDateTimeOffset();
        (expiresAt - clock.GetProperty("renewsAt").GetDateTimeOffset()).ShouldBe(TimeSpan.FromSeconds(30));
        clock.GetProperty("permissions").GetArrayLength().ShouldBe(0);
    }

    /// <summary>The realm's mapper writes the claim multivalued, so a single grant may arrive as a bare string.</summary>
    [Theory]
    [InlineData("""{"permission":["orders:write","orders:cancel"]}""", new[] { "orders:write", "orders:cancel" })]
    [InlineData("""{"permission":"orders:write"}""", new[] { "orders:write" })]
    [InlineData("""{"permission":["orders:write",1,null,{"a":2}]}""", new[] { "orders:write" })]
    [InlineData("""{"preferred_username":"browser"}""", new string[0])]
    [InlineData("""{"permission":7}""", new string[0])]
    [InlineData("""[1,2]""", new string[0])]
    [InlineData("""true""", new string[0])]
    public void The_clock_reads_the_permission_claim_as_an_array_or_a_bare_string(string claims, string[] expected)
    {
        IdentityEndpoints.Permissions(JsonDocument.Parse(claims).RootElement).ShouldBe(expected);
    }

    [Fact]
    public async Task The_clock_mints_nothing_and_says_so_for_a_custom_identity_never_granted_or_anonymous()
    {
        // The configured demo token is minted first, so the custom password is read against a cache that holds demo and does not
        // depend on which test of this shared host ran before.
        (await client.PostAsJsonAsync("/api/identity/token", new { username = "demo" }, Token)).StatusCode.ShouldBe(HttpStatusCode.OK);

        JsonElement custom = await (await client.PostAsJsonAsync(
            "/api/identity/clock",
            new { username = "demo", password = "never-sent" },
            Token))
            .Content.ReadFromJsonAsync<JsonElement>(Token);
        JsonElement anonymous = await (await client.PostAsJsonAsync(
            "/api/identity/clock",
            new { username = (string?)null },
            Token))
            .Content.ReadFromJsonAsync<JsonElement>(Token);

        custom.GetProperty("held").GetBoolean().ShouldBeFalse();
        custom.GetProperty("expiresAt").ValueKind.ShouldBe(JsonValueKind.Null);
        anonymous.GetProperty("held").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task A_wrong_password_returns_keycloaks_401_body_as_is()
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/identity/token",
            new { username = "demo", password = "wrong" },
            Token);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/json");
        (await response.Content.ReadAsStringAsync(Token)).ShouldBe("""{"error":"invalid_grant","error_description":"Invalid user credentials"}""");
    }

    [Fact]
    public async Task Anonymous_and_unknown_users_are_problems()
    {
        HttpResponseMessage anonymous = await client.PostAsJsonAsync(
            "/api/identity/token",
            new { username = (string?)null },
            Token);
        anonymous.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await anonymous.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("title").GetString().ShouldBe("Anonymous has no token");

        HttpResponseMessage unknown = await client.PostAsJsonAsync(
            "/api/identity/token",
            new { username = "nobody" },
            Token);
        unknown.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await unknown.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("title").GetString().ShouldBe("Unknown realm user");
    }
}
