using Admin.Host.Security;
using Shouldly;

namespace Admin.Host.Tests.Security;

public sealed class ContentSecurityPolicyTests
{
    /// <summary>
    /// The switch <c>@angular/build</c>'s critical-CSS inlining (Beasties) writes into a production index.html, as the
    /// build of 2026-12-04 wrote it, and its hash as blueprint-frontend's <c>src/index.html</c> admits it there: a value
    /// computed elsewhere, so this holds the hashing to what a browser computes, not to itself.
    /// </summary>
    private const string BeastiesSwitch =
        "document.querySelectorAll('link[data-beasties-media]').forEach(function(l){l.media=l.getAttribute('data-beasties-media');l.removeAttribute('data-beasties-media')})";

    private const string BeastiesHash = "sha256-LMY6wYoFV9I4wWzxaq1N/dTpl4iurQktw706UCHK3vM=";

    [Fact]
    public void An_inline_script_is_hashed_as_a_browser_hashes_it_and_a_script_with_a_src_is_not()
    {
        string html =
            "<body><app-root></app-root>" +
            "<script src=\"polyfills-X.js\" type=\"module\"></script><script SRC='main-Y.js' type=\"module\"></script>" +
            $"<script>{BeastiesSwitch}</script></body>";

        ContentSecurityPolicy.InlineScriptHashes(html).ShouldBe([BeastiesHash]);
    }

    [Fact]
    public void The_policy_is_the_owners_shape_with_each_hash_beside_self()
    {
        ContentSecurityPolicy.For([BeastiesHash]).ShouldBe(
            $"default-src 'self'; script-src 'self' '{BeastiesHash}'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; " +
            "object-src 'none'; base-uri 'self'; frame-ancestors 'none'");
    }

    [Fact]
    public void With_no_build_the_policy_admits_no_inline_script()
    {
        new ContentSecurityPolicy(null).Header.ShouldBe(ContentSecurityPolicy.For([]));
        ContentSecurityPolicy.For([]).ShouldContain("script-src 'self';");
    }
}
