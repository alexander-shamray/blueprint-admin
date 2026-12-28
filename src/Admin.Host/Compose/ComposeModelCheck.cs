using System.Text.Json;
using Admin.Host.Config;
using Admin.Host.Jobs;

namespace Admin.Host.Compose;

/// <summary>
/// The Compose model's check of a manifest's Compose files (adopter manifest design §5.7), once at start against a
/// stack: <see cref="ComposeService.ConfigAsync"/> with the platform's file alone, then with the manifest's after it.
/// Files Compose refuses, or a merged model changing a platform entry but by a Redis user mount, refuse it (§5.6).
/// </summary>
public static class ComposeModelCheck
{
    /// <summary>
    /// The platform's Redis services, into which an outside service binds its Redis user's <c>.conf</c> read-only
    /// straight under <see cref="RedisUserDirectory"/> (ADR-288, blueprint-backend's
    /// <c>deploy/compose/rabbitmq/README.md</c>). Copied and cited; <c>ComposeDriftTests</c> holds both.
    /// </summary>
    internal static readonly IReadOnlyList<string> RedisUserServices = ["redis-cache", "redis-coordination"];

    internal const string RedisUserDirectory = "/usr/local/etc/redis/outside/";

    public static async Task<ManifestLoad> CheckAsync(
        ManifestLoad load,
        IProcessRunner runner,
        RepoPaths paths,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (load.State != ManifestState.Loaded || load.ComposeFiles.Count == 0)
        {
            return load;
        }

        CommandOutput platform = await new ComposeService(runner, paths, time).ConfigAsync(cancellationToken);

        if (platform.Error is not null)
        {
            return ManifestLoad.Refused(
                load.Path!,
                [$"Compose could not read the platform's file, so composeFiles went unchecked: {platform.Error}"]);
        }

        CommandOutput merged =
            await new ComposeService(runner, paths, time, new StackServices(load)).ConfigAsync(cancellationToken);

        if (merged.Error is not null)
        {
            return ManifestLoad.Refused(
                load.Path!,
                [$"Compose refuses the platform's file with composeFiles after it: {merged.Error}"]);
        }

        IReadOnlyList<string> errors = Changed(string.Join('\n', platform.Stdout), string.Join('\n', merged.Stdout));

        return errors.Count == 0 ? load : ManifestLoad.Refused(load.Path!, errors);
    }

    /// <summary>
    /// Every entry of the platform's model the merged one does not hold as it is: a top-level map's entries one by one
    /// (a service, a network, a volume), so the manifest may add beside them, and any other top-level value whole (the
    /// project's <c>name</c>), compared as JSON values whatever their key order, bar a Redis user mount.
    /// </summary>
    internal static IReadOnlyList<string> Changed(string platformJson, string mergedJson)
    {
        try
        {
            using JsonDocument platform = JsonDocument.Parse(platformJson);
            using JsonDocument merged = JsonDocument.Parse(mergedJson);
            List<string> errors = [];

            foreach (JsonProperty top in platform.RootElement.EnumerateObject())
            {
                bool held = merged.RootElement.TryGetProperty(top.Name, out JsonElement after);

                if (top.Value.ValueKind != JsonValueKind.Object)
                {
                    if (!held || !JsonElement.DeepEquals(top.Value, after))
                    {
                        errors.Add(Change(top.Name));
                    }

                    continue;
                }

                foreach (JsonProperty entry in top.Value.EnumerateObject())
                {
                    if (!held
                        || after.ValueKind != JsonValueKind.Object
                        || !after.TryGetProperty(entry.Name, out JsonElement entryAfter)
                        || !(JsonElement.DeepEquals(entry.Value, entryAfter)
                            || (top.Name == "services" && OnlyRedisUsersMounted(entry, entryAfter))))
                    {
                        errors.Add(Change($"{top.Name}.{entry.Name}"));
                    }
                }
            }

            return errors;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return [$"Compose's model could not be read to check composeFiles against: {e.Message}"];
        }

        static string Change(string what) =>
            $"composeFiles change the platform's {what}; a manifest adds to the Compose model and changes none of it"
            + (RedisUserServices.Any(s => what == $"services.{s}")
                ? $" but a read-only bind of a .conf file straight under {RedisUserDirectory} (ADR-288)."
                : ".");
    }

    // Every key of the platform's Redis service held as it is, and every mount of its volumes in any order; each
    // mount the merged service adds is a Redis user's.
    private static bool OnlyRedisUsersMounted(JsonProperty service, JsonElement after)
    {
        const string Volumes = "volumes";

        if (!RedisUserServices.Contains(service.Name)
            || service.Value.ValueKind != JsonValueKind.Object
            || after.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        JsonProperty[] kept = [.. service.Value.EnumerateObject().Where(p => p.Name != Volumes)];

        if (kept.Length != after.EnumerateObject().Count(p => p.Name != Volumes)
            || kept.Any(p =>
                !after.TryGetProperty(p.Name, out JsonElement value) || !JsonElement.DeepEquals(p.Value, value)))
        {
            return false;
        }

        List<JsonElement>? added = Mounts(after);

        foreach (JsonElement mount in Mounts(service.Value) ?? [])
        {
            int at = added?.FindIndex(m => JsonElement.DeepEquals(m, mount)) ?? -1;

            if (at < 0)
            {
                return false;
            }

            added!.RemoveAt(at);
        }

        return added is not null && added.All(RedisUserMount);

        static List<JsonElement>? Mounts(JsonElement service) =>
            !service.TryGetProperty(Volumes, out JsonElement mounts) ? []
            : mounts.ValueKind == JsonValueKind.Array ? [.. mounts.EnumerateArray()]
            : null;
    }

    private static bool RedisUserMount(JsonElement mount)
    {
        if (mount.ValueKind != JsonValueKind.Object
            || !mount.TryGetProperty("type", out JsonElement type)
            || type.ValueKind != JsonValueKind.String
            || type.GetString() != "bind"
            || !mount.TryGetProperty("read_only", out JsonElement readOnly)
            || readOnly.ValueKind != JsonValueKind.True
            || !mount.TryGetProperty("target", out JsonElement target)
            || target.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        string path = target.GetString()!;
        string file = path.StartsWith(RedisUserDirectory, StringComparison.Ordinal)
            ? path[RedisUserDirectory.Length..]
            : "";

        return file.Length > ".conf".Length && !file.Contains('/') && file.EndsWith(".conf", StringComparison.Ordinal);
    }
}
