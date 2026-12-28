using Admin.Host.Assistant;
using Admin.Host.Fakes;
using Admin.Host.Tests.TestSupport;
using Common.Assistant;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Admin.Host.Tests.Assistant;

/// <summary>
/// The admin's redactor and its one exemption (AI assistant design §10): a realm user still on the password the
/// realm export publishes for it is not a secret, so its name survives; any other password is redacted as given.
/// </summary>
public sealed class AdminRedactorTests(AdminHostFactory factory) : IClassFixture<AdminHostFactory>, IDisposable
{
    private readonly List<WebApplicationFactory<Program>> hosts = [];

    public void Dispose()
    {
        foreach (WebApplicationFactory<Program> host in hosts)
        {
            host.Dispose();
        }
    }

    private IRedactor Redactor(params (string Key, string Value)[] settings)
    {
        WebApplicationFactory<Program> host = factory.WithWebHostBuilder(b =>
        {
            foreach ((string key, string value) in settings)
            {
                b.UseSetting(key, value);
            }
        });
        hosts.Add(host);

        return host.Services.GetRequiredService<AssistantRuntime>().Core!.Redactor;
    }

    [Fact]
    public void The_default_users_published_passwords_leave_their_names_and_the_privacy_service_alone()
    {
        const string Text = "demo signs in as browser; privacy-api drains privacy-completions for the privacy user";

        Redactor().Redact(Text, AssistantRuntime.Operator).ShouldBe(Text);
    }

    [Fact]
    public void A_default_username_configured_with_its_published_password_is_still_exempt()
    {
        Redactor(("Admin:Users:0:Username", "demo"), ("Admin:Users:0:Password", "demo"))
            .Redact("demo", AssistantRuntime.Operator)
            .ShouldBe("demo");
    }

    [Fact]
    public void A_password_changed_from_its_default_is_redacted()
    {
        Redactor(("Admin:Users:0:Username", "demo"), ("Admin:Users:0:Password", "demo-changed-pa55"))
            .Redact("signed in with demo-changed-pa55", AssistantRuntime.Operator)
            .ShouldBe($"signed in with {FixtureScrubber.Scrubbed}");
    }

    [Fact]
    public void Another_users_password_that_matches_a_default_name_is_redacted()
    {
        // Only the published pair is exempt: "privacy" as the password of a user the realm export does not ship is a
        // secret like any other, so the word goes.
        Redactor(("Admin:Users:0:Username", "ops"), ("Admin:Users:0:Password", "privacy"))
            .Redact("privacy-api", AssistantRuntime.Operator)
            .ShouldBe($"{FixtureScrubber.Scrubbed}-api");
    }

    [Theory]
    [InlineData("ab;cd-pa55")]
    [InlineData("ab&cd-pa55")]
    [InlineData("ab cd-pa55")]
    [InlineData("ab\"cd-pa55")]
    [InlineData("ab'cd-pa55")]
    [InlineData("ab&cd ef;gh\"ij'kl")]
    public void A_password_holding_a_character_a_pattern_ends_at_is_redacted_whole(string password)
    {
        IRedactor redactor = Redactor(("Admin:Users:0:Username", "ops"), ("Admin:Users:0:Password", password));

        redactor.Redact($"login failed, Password={password} for ops", AssistantRuntime.Operator)
            .ShouldBe($"login failed, Password={FixtureScrubber.Scrubbed} for ops");
        redactor.Redact($"signed in with {password}", AssistantRuntime.Operator)
            .ShouldBe($"signed in with {FixtureScrubber.Scrubbed}");
    }

    [Theory]
    [InlineData("12ab-pa55", "12ab-pa55")]
    [InlineData("-1ab-pa55", "-1ab-pa55")]
    [InlineData("1234", "1234567")]
    public void A_password_that_opens_as_a_number_leaves_no_tail_as_a_bare_json_value(string known, string written)
    {
        string redacted = Redactor(("Admin:Users:0:Username", "ops"), ("Admin:Users:0:Password", known))
            .Redact($"\"password\": {written}, next", AssistantRuntime.Operator);

        redacted.Replace("\"", string.Empty, StringComparison.Ordinal)
            .ShouldBe($"password: {FixtureScrubber.Scrubbed}, next");
    }

    [Fact]
    public void A_known_password_inside_another_known_one_leaves_no_tail()
    {
        Redactor(
                ("Admin:Users:0:Username", "ops"),
                ("Admin:Users:0:Password", "12ab"),
                ("Admin:Users:1:Username", "dev"),
                ("Admin:Users:1:Password", "Prod12ab-hunter"))
            .Redact("signed in with Prod12ab-hunter", AssistantRuntime.Operator)
            .ShouldBe($"signed in with {FixtureScrubber.Scrubbed}");
    }

    [Fact]
    public void A_known_password_that_opens_a_longer_unknown_one_leaves_no_tail()
    {
        // The value goes before the patterns, so what stands in for it must not read as a secret already scrubbed.
        Redactor(("Admin:Users:0:Username", "ops"), ("Admin:Users:0:Password", "ab!cd"))
            .Redact("Password=ab!cd-and-more", AssistantRuntime.Operator)
            .ShouldBe($"Password={FixtureScrubber.Scrubbed}");
    }

    [Fact]
    public void A_known_password_that_is_a_keys_name_does_not_hide_the_key_from_the_patterns()
    {
        Redactor(("Admin:Users:0:Username", "ops"), ("Admin:Users:0:Password", "secret"))
            .Redact("client_secret=unknown-pa55", AssistantRuntime.Operator)
            .ShouldNotContain("unknown-pa55");
    }
}
