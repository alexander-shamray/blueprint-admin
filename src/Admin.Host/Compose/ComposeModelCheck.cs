using System.Text.Json;
using Admin.Host.Config;
using Admin.Host.Jobs;

namespace Admin.Host.Compose;

/// <summary>
/// The Compose model's check of a manifest's Compose files (adopter manifest design §5.7), once at start against a
/// stack: <see cref="ComposeService.ConfigAsync"/> with the platform's file alone, then with the manifest's after it.
/// Files Compose refuses, or a merged model holding a platform entry other than as it is, refuse the manifest (§5.6).
/// </summary>
public static class ComposeModelCheck
{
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
                load.Path!, [$"Compose refuses the platform's file with composeFiles after it: {merged.Error}"]);
        }

        IReadOnlyList<string> errors = Changed(string.Join('\n', platform.Stdout), string.Join('\n', merged.Stdout));

        return errors.Count == 0 ? load : ManifestLoad.Refused(load.Path!, errors);
    }

    /// <summary>
    /// Every entry of the platform's model the merged one does not hold as it is: a top-level map's entries one by one
    /// (a service, a network, a volume), so the manifest may add beside them, and any other top-level value whole (the
    /// project's <c>name</c>), compared as JSON values whatever their key order.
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
                        || !JsonElement.DeepEquals(entry.Value, entryAfter))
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
            $"composeFiles change the platform's {what}; a manifest adds to the Compose model and changes none of it.";
    }
}
