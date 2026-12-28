using System.Text.Json;
using Admin.Host.Broker;
using Admin.Host.Config;
using Admin.Host.Fakes;
using Admin.Host.Identity;
using Common.Assistant;

namespace Admin.Host.Assistant;

/// <summary>
/// The admin's redactor (AI assistant design §10): every secret the host knows as an exact value, longest first, and
/// <see cref="FixtureScrubber"/>'s rules. The one exemption is a realm user still on the password the realm export
/// publishes (<see cref="RealmUsers.HasPublishedPassword"/>).
/// </summary>
public sealed class AdminRedactor(AdminOptions options, DeadLetterService deadLetters) : IRedactor
{
    // Stands in for a secret taken before the rules run. A plain word, so a rule reads it as part of the value around
    // it: Scrubbed there would read as a value already clean, and what follows it would stay.
    private const string Taken = "RedactedBeforeTheRules";

    public string Redact(string text, Caller caller)
    {
        ILookup<bool, string> secrets = Secrets().OrderByDescending(s => s.Length).ToLookup(IsPlainWord);

        // A rule may end inside a secret that is not a plain word, and the rest would no longer match the exact value,
        // so those go first. No rule ends inside a plain word, and one may be a key's name ("secret") a rule needs.
        string taken = Replace(text, secrets[false], Taken);
        string scrubbed = Replace(FixtureScrubber.Scrub(taken), [Taken], FixtureScrubber.Scrubbed);

        return Replace(scrubbed, secrets[true], FixtureScrubber.Scrubbed);
    }

    private static string Replace(string text, IEnumerable<string> secrets, string replacement) =>
        secrets.Aggregate(text, (current, secret) => current.Replace(secret, replacement, StringComparison.Ordinal));

    private static bool IsPlainWord(string secret) => secret.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    private IEnumerable<string> Secrets()
    {
        // A published default is the user's own name: redacting it would take demo, browser and privacy out of every
        // question and read, and protect nothing, since the backend's repository is public.
        List<string> secrets = [.. RealmUsers.Of(options).Where(u => !RealmUsers.HasPublishedPassword(u)).Select(u => u.Password), options.SqlPassword];

        if (BffReplayConnections.BrokerPassword(options) is { } password)
        {
            secrets.Add(password);
            secrets.Add(Uri.UnescapeDataString(password));
        }

        if (deadLetters.MintedPassword is { } minted)
        {
            secrets.Add(minted);
        }

        // Each also as the host writes it elsewhere, where the exact value would not match: in a PowerShell single-quoted
        // string, a quote doubled (a load run step's command line, LoadRunService), and inside a read tool's JSON
        // result, escaped by the encoder AdminReadTools serializes with.
        return secrets
            .SelectMany(s => new[] { s, s.Replace("'", "''", StringComparison.Ordinal) })
            .SelectMany(s => new[] { s, JsonEncodedText.Encode(s, AdminReadTools.Json.Encoder).Value })
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.Ordinal);
    }
}
