using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.FileProviders;

namespace Admin.Host.Security;

/// <summary>
/// The console's Content-Security-Policy (spec §8): scripts from its own origin only, so markup that reached a page could
/// run nothing, and no page may frame it. The one inline script a build writes, the critical-CSS inlining's switch of the
/// stylesheet from <c>print</c> to <c>all</c>, is admitted by its hash, which is read from the built <c>index.html</c>
/// rather than kept here: a copy would go stale with the next <c>@angular/build</c>, and the console would load unstyled.
/// The file is read again whenever it changes, so a rebuild under a running host is served with its own hashes.
/// </summary>
/// <remarks>
/// Styles keep <c>'unsafe-inline'</c>: Angular puts every component's styles in a <c>style</c> element. Images admit
/// <c>data:</c> because the mail frame's <c>srcdoc</c> inherits this policy beside its own, and its own admits them. No
/// <c>'unsafe-eval'</c>: the only <c>Function</c> call in the build is lodash's fallback for a global object, which a
/// browser never reaches. The smoke fails on any violation the browser reports (<c>e2e/fixtures.ts</c>).
/// </remarks>
public sealed partial class ContentSecurityPolicy(IFileProvider? spaFiles)
{
    public const string IndexFile = "index.html";

    private Snapshot? last;

    /// <summary>The header for a response now: the hashes of the inline scripts in the served <c>index.html</c>, if there is one.</summary>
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

    /// <summary>The policy with <paramref name="scriptHashes"/> admitted beside the console's own origin.</summary>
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

    /// <summary>
    /// <c>sha256-</c> and the base64 digest of each inline script's text, as a browser hashes it, in document order; a
    /// script with a <c>src</c> is admitted by <c>'self'</c> instead.
    /// </summary>
    public static IReadOnlyList<string> InlineScriptHashes(string html) =>
        [.. ScriptElement().Matches(html)
            .Where(m => !SrcAttribute().IsMatch(m.Groups["attributes"].Value))
            .Select(m => "sha256-" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(m.Groups["body"].Value))))
            .Distinct(StringComparer.Ordinal)];

    [GeneratedRegex(@"<script(?<attributes>[^>]*)>(?<body>.*?)</script\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ScriptElement();

    [GeneratedRegex(@"\bsrc\s*=", RegexOptions.IgnoreCase)]
    private static partial Regex SrcAttribute();

    private sealed record Snapshot(DateTimeOffset Modified, long Length, string Header);
}
