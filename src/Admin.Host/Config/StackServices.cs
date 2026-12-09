namespace Admin.Host.Config;

/// <summary>
/// The services the console operates: <see cref="PlatformServices.All"/>, then a loaded adopter manifest's rows in file
/// order (adopter manifest design §6), built once. The probe, health operations, API catalogue, proxy allow-list and
/// assistant's platform reads take it; the drift tests read <see cref="PlatformServices.All"/> alone.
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
