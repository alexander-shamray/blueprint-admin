using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.FileProviders;

namespace Admin.Host.Security;

/// <summary>
/// The console's Content-Security-Policy (spec §8). The build's inline scripts are admitted by hashes read from the
/// built <c>index.html</c>, again whenever it changes: a copy kept here would go stale with the next
/// <c>@angular/build</c> and leave the console unstyled. The smoke fails on a violation (<c>e2e/fixtures.ts</c>).
/// </summary>
public sealed partial class ContentSecurityPolicy(IFileProvider? spaFiles)
{
    public const string IndexFile = "index.html";

    private Snapshot? last;

    /// <summary>The header for a response now, with the served <c>index.html</c>'s inline-script hashes.</summary>
    public string Header
    {
        get
        {
            IFileInfo? index = spaFiles?.GetFileInfo(IndexFile);

            if (index is not { Exists: true })
            {
                return For([]);
            }

            Snapshot? seen = last;

            if (seen is not null && seen.Modified == index.LastModified && seen.Length == index.Length)
            {
                return seen.Header;
            }

            string html;

            try
            {
                using StreamReader reader = new(index.CreateReadStream(), Encoding.UTF8);
                html = reader.ReadToEnd();
            }
            catch (IOException)
            {
                // A build is rewriting the file: the next response reads it again.
                return For([]);
            }

            Snapshot fresh = new(index.LastModified, index.Length, For(InlineScriptHashes(html)));
            last = fresh;

            return fresh.Header;
        }
    }

    /// <summary>
    /// Styles stay inline because Angular emits component styles as <c>style</c> elements; <c>data:</c> images because
    /// the mail frame's <c>srcdoc</c> inherits this policy and its own admits them. No <c>'unsafe-eval'</c>: the
    /// build's one <c>Function</c> call is lodash's global-object fallback, which a browser never reaches.
    /// </summary>
    public static string For(IEnumerable<string> scriptHashes) =>
        string.Join(
            "; ",
            "default-src 'self'",
            string.Join(' ', ["script-src 'self'", .. scriptHashes.Select(h => $"'{h}'")]),
            "style-src 'self' 'unsafe-inline'",
            "img-src 'self' data:",
            "object-src 'none'",
            "base-uri 'self'",
            "frame-ancestors 'none'");

    /// <summary>Each inline script's text, hashed as a browser hashes it; one with a src is left to 'self'.</summary>
    public static IReadOnlyList<string> InlineScriptHashes(string html) =>
        [.. ScriptElement().Matches(html)
            .Where(m => !SrcAttribute().IsMatch(m.Groups["attributes"].Value))
            .Select(m => Sha256(m.Groups["body"].Value))
            .Distinct(StringComparer.Ordinal)];

    private static string Sha256(string script) =>
        "sha256-" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(script)));

    [GeneratedRegex(
        @"<script(?<attributes>[^>]*)>(?<body>.*?)</script\s*>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ScriptElement();

    [GeneratedRegex(@"\bsrc\s*=", RegexOptions.IgnoreCase)]
    private static partial Regex SrcAttribute();

    private sealed record Snapshot(DateTimeOffset Modified, long Length, string Header);
}
