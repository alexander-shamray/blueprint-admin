namespace Admin.Host.Config;

/// <summary>
/// The services the console operates: <see cref="PlatformServices.All"/> first, then the rows a loaded adopter
/// manifest adds, in file order (adopter manifest design §6). Built once at start and never written again; the
/// readiness probe, the health operations, the API catalogue, the proxy's allow-list and the assistant's platform
/// reads take this list, and the drift tests keep reading <see cref="PlatformServices.All"/> alone.
/// </summary>
public sealed class StackServices
{
    /// <summary>The platform's rows alone, as with no manifest.</summary>
    public static readonly StackServices Platform = new(ManifestLoad.None);

    public StackServices(ManifestLoad manifest)
    {
        Manifest = manifest;
        All = [.. PlatformServices.All, .. manifest.Services];
    }

    public ManifestLoad Manifest { get; }

    public IReadOnlyList<PlatformService> All { get; }

    /// <summary>The services with an HTTP surface of their own, which the probe, health and proxy reach.</summary>
    public IEnumerable<PlatformService> WithUrl => All.Where(s => s.Url is not null);

    /// <summary>The services whose OpenAPI document the API catalogue reads.</summary>
    public IEnumerable<PlatformService> WithOpenApi => All.Where(s => s.OpenApi);
}
