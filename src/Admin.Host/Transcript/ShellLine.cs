using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Admin.Host.Fakes;
using Admin.Host.Jobs;

namespace Admin.Host.Transcript;

/// <summary>
/// A command or a request as a person would type it in bash. Each word passes through
/// <see cref="FixtureScrubber.Scrub"/> and is then single-quoted unless it is made only of characters no shell treats
/// specially. The quoted line is never scrubbed again: the form rule's value may be a quote, so a second pass over
/// <c>'…?password='</c> takes the closing quote and every line after it in a script reads inverted.
/// </summary>
public static partial class ShellLine
{
    /// <summary>
    /// The argv as given, never joined into a shell string by the host, the child's variables first as bash has it.
    /// Each word loses <see cref="ProcessSpec.Secrets"/> by value, is scrubbed and then quoted, so a placeholder is not
    /// read as a redirection. A secret the argv splits across two words is not caught; no command here has one.
    /// </summary>
    public static string Command(ProcessSpec spec) =>
        // Stdin is where a value goes that must not be seen (ProcessSpec.StandardInput), so printf pipes it scrubbed.
        (spec.StandardInput is null ? "" : $"printf '%s' {Quote(FixtureScrubber.Scrubbed)} | ")
        + string.Join(
            ' ',
            (spec.Environment ?? new Dictionary<string, string>()).Select(v => $"{v.Key}={Secret(spec, v.Value)}")
                .Concat(new[] { spec.FileName }.Concat(spec.Arguments).Select(w => Secret(spec, w))));

    private static string Secret(ProcessSpec spec, string word) => Word(spec.Shown(word));

    /// <summary>
    /// The curl for the message the proxy built, headers as it sends them. The token it attached and any
    /// Authorization a caller pasted keep their scheme and lose their value, and a Cookie keeps its names and loses
    /// its values: the credential headers the API screen's history drops (<c>CREDENTIAL_HEADERS</c> in
    /// request-builder.ts), which the scrubber's patterns cannot recognise in an opaque value. Each word is scrubbed
    /// before it is quoted, as <see cref="Command"/> does, so no placeholder breaks the quoting. A GET or HEAD
    /// carrying a body names its method, since curl would otherwise send the body as a POST. Content-Length is
    /// curl's to set. A URL with a bracket or a brace turns curl's globbing off, which would refuse it or send several.
    /// </summary>
    public static string Curl(HttpRequestMessage message, string? body)
    {
        bool hasBody = body is { Length: > 0 };
        string url = message.RequestUri!.AbsoluteUri;
        List<string> words = ["curl", "-i"];

        if (url.IndexOfAny(['[', ']', '{', '}']) >= 0)
        {
            words.Add("--globoff");
        }

        words.AddRange(message.Method.Method switch
        {
            "GET" when !hasBody => [],
            "HEAD" when !hasBody => ["--head"],
            string method => ["-X", method],
        });
        words.Add(Word(url));

        // NonValidated, because enumerating the headers themselves parses each raw value, hands back the parts, and
        // stores the parse into the message before it is sent: Accept's "a/b;q=0.5" goes out as "a/b; q=0.5".
        IEnumerable<KeyValuePair<string, HeaderStringValues>> content = message.Content is null ? [] : message.Content.Headers.NonValidated;

        foreach ((string name, HeaderStringValues values) in message.Headers.NonValidated.Concat(content))
        {
            if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // curl reads "Name:" with nothing after it as "remove this header"; "Name;" is how it sends one empty.
            // Judged on the raw value, so an empty credential reads as empty and not as a value that was withheld,
            // and on the elided one, since a Cookie of separators alone elides to nothing.
            string value = values.ToString();
            string shown = string.IsNullOrWhiteSpace(value) ? "" : Elided(name, value);
            words.Add("-H");
            words.Add(Word(shown.Length == 0 ? $"{name};" : $"{name}: {shown}"));
        }

        if (hasBody)
        {
            words.Add("--data-raw");
            words.Add(Word(body!));
        }

        return string.Join(' ', words);
    }

    /// <summary>POSIX single quotes, with an embedded quote closed, escaped and reopened.</summary>
    public static string Quote(string word) =>
        word.Length > 0 && Plain().IsMatch(word) ? word : $"'{word.Replace("'", @"'\''", StringComparison.Ordinal)}'";

    private static string Word(string word) => Quote(FixtureScrubber.Scrub(word));

    private static string Elided(string name, string value)
    {
        if (name.EndsWith("Authorization", StringComparison.OrdinalIgnoreCase))
        {
            return value.Split(' ', 2) is [string scheme, _] ? $"{scheme} {FixtureScrubber.Scrubbed}" : FixtureScrubber.Scrubbed;
        }

        if (name.Equals("Cookie", StringComparison.OrdinalIgnoreCase))
        {
            // A cookie with no name is a bare value, and keeps nothing.
            return string.Join("; ", value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(pair => pair.Contains('=') ? $"{pair.Split('=', 2)[0]}={FixtureScrubber.Scrubbed}" : FixtureScrubber.Scrubbed));
        }

        // X-Api-Key and its kind carry an opaque credential the scrubber's patterns cannot see in a "Name: value" word.
        bool credential = CredentialNameParts.Any(part => name.Contains(part, StringComparison.OrdinalIgnoreCase));

        return credential ? FixtureScrubber.Scrubbed : value;
    }

    private static readonly string[] CredentialNameParts = ["key", "token", "secret", "auth"];

    // \z, not $: .NET's $ also matches before a final \n, and a word ending in one would be left unquoted.
    [GeneratedRegex(@"^[A-Za-z0-9_@%+=:,./-]+\z")]
    private static partial Regex Plain();
}
