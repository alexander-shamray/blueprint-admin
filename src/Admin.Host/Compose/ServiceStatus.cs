namespace Admin.Host.Compose;

/// <summary>
/// One Compose service as <c>docker compose ps</c> reports it. Health is null with no healthcheck;
/// <see cref="ConfigFiles"/> name the Compose files its container came from (null when <c>ps</c> printed no labels), so
/// an override in force is observed; <see cref="Name"/> is the stack service it is, null for one no record names.
/// </summary>
public sealed record ServiceStatus(
    string Service,
    string State,
    string? Health,
    int? ExitCode,
    IReadOnlyList<int> PublishedPorts,
    IReadOnlyList<string>? ConfigFiles = null,
    string? Name = null);
