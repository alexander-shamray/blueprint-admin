using System.Text.Json;
using System.Text.RegularExpressions;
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
public sealed partial class AdminRedactor(AdminOptions options, DeadLetterService deadLetters) : IRedactor
{
    // Stands in for a secret taken before the rules run. A plain word, so a rule reads it as part of the value around
    // it: Scrubbed there would read as a value already clean, and what follows it would stay.
    private const string Taken = "RedactedBeforeTheRules";

    public string Redact(string text, Caller caller) => Redact(text);

    /// <summary>
    /// The same for a read tool, which redacts the text it filters or cuts before the core sees the result.
    /// </summary>
    public string Redact(string text)
    {
        string[] all = [.. Secrets().OrderByDescending(s => s.Length)];
        string[] broken = [.. all.Where(s => !Unbroken().IsMatch(s))];

        // A rule may end inside a secret that is not unbroken, and the rest would no longer match the exact value, so
        // those go first, and with them any that holds one, which would lose its middle. The others wait, since one may
        // be a key's name ("secret") a rule needs.
        ILookup<bool, string> first = all.ToLookup(s => broken.Any(b => s.Contains(b, StringComparison.Ordinal)));
        string taken = Replace(text, first[true], Taken);
        string scrubbed = Replace(FixtureScrubber.Scrub(taken), [Taken], FixtureScrubber.Scrubbed);

        return Replace(scrubbed, first[false], FixtureScrubber.Scrubbed);
    }

    private static string Replace(string text, IEnumerable<string> secrets, string replacement) =>
        secrets.Aggregate(text, (current, secret) => current.Replace(secret, replacement, StringComparison.Ordinal));

    /// <summary>
    /// A secret no rule ends inside: a word, or a number. One that opens as a number and goes on as a word is neither,
    /// since the rules for a JSON field take a bare number and stop where it does.
    /// </summary>
    [GeneratedRegex(@"\A(?:(?!-?[0-9])[A-Za-z0-9_-]+|-?[0-9][0-9eE-]*)\z")]
    private static partial Regex Unbroken();

    private IEnumerable<string> Secrets()
    {
        // A published default is the user's own name: redacting it would take demo, browser and privacy out of every
        // question and read, and protect nothing, since the backend's repository is public.
        List<string> secrets =
        [
            .. RealmUsers.Of(options).Where(u => !RealmUsers.HasPublishedPassword(u)).Select(u => u.Password),
            options.SqlPassword
        ];

        if (BffReplayConnections.BrokerPassword(options) is { } password)
        {
            secrets.Add(password);
            secrets.Add(Uri.UnescapeDataString(password));
        }

        if (deadLetters.MintedPassword is { } minted)
        {
            secrets.Add(minted);
        }

        // Each also as the host writes it elsewhere, where the exact value would not match: in a PowerShell
        // single-quoted string, a quote doubled (a load run step's command line, LoadRunService), inside JSON a service
        // wrote (a body, a structured log line) by either encoder, and each of those inside a read tool's JSON result,
        // escaped once more.
        return secrets
            .SelectMany(s => new[] { s, s.Replace("'", "''", StringComparison.Ordinal) })
            .SelectMany(s => new[] { s, Escaped(s), JsonEncodedText.Encode(s).Value })
            .SelectMany(s => new[] { s, Escaped(s) })
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.Ordinal);
    }

    /// <summary>As the encoder <see cref="AdminReadTools"/> serializes with writes it.</summary>
    private static string Escaped(string secret) => JsonEncodedText.Encode(secret, AdminReadTools.Json.Encoder).Value;
}
