using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Admin.Host.Workspace;

/// <summary>The workspace as served: its JSON, and the strong entity tag of exactly those bytes.</summary>
/// <param name="Json">The document, compact.</param>
/// <param name="Etag">Quoted, as the <c>ETag</c> and <c>If-Match</c> headers carry it.</param>
/// <param name="KeptAside">Set when the file on disk could not be used and was moved here; <paramref name="Json"/> is then the default.</param>
/// <param name="Newer">Set for a newer console's file, left in place: why each read and write is refused.</param>
public sealed record WorkspaceSnapshot(string Json, string Etag, string? KeptAside = null, string? Newer = null);

public enum SaveOutcome
{
    Saved,

    /// <summary>The <c>If-Match</c> etag is not the current one; the snapshot is the current workspace.</summary>
    Stale,

    /// <summary>The document fails the schema; <see cref="SaveResult.Problem"/> says how.</summary>
    Invalid,

    /// <summary>A newer console wrote the saved file, so nothing is written over it; the problem says so.</summary>
    Newer,
}

public sealed record SaveResult(SaveOutcome Outcome, WorkspaceSnapshot? Snapshot, string? Problem);

/// <summary>
/// The operator's pages, in one file, <c>workspace.json</c> under <c>Admin:DataDir</c> (widget-workspace spec §6.1). It is
/// written whole, to a temp file and then renamed over the old one, under a lock, so a crash leaves the old document or the
/// new and a second tab's save is told so by the etag instead of overwriting the first. The document is kept as parsed JSON
/// and never as a typed model, so a widget type or a field this console does not know is saved back untouched.
/// </summary>
public sealed partial class WorkspaceStore(
    string directory,
    TimeProvider time,
    ILogger<WorkspaceStore>? log = null,
    int version = WorkspaceSchema.Current,
    IReadOnlyList<Func<JsonObject, JsonObject>>? migrations = null)
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Lock gate = new();
    private readonly IReadOnlyList<Func<JsonObject, JsonObject>> steps = migrations ?? WorkspaceMigrations.All;

    private string FilePath => Path.Combine(directory, "workspace.json");

    /// <summary>The saved workspace, or the default when there is none or the file cannot be used.</summary>
    public WorkspaceSnapshot Read()
    {
        lock (gate)
        {
            return ReadUnlocked();
        }
    }

    /// <summary>Replaces the workspace with <paramref name="document"/> when <paramref name="ifMatch"/> is the current etag.</summary>
    public SaveResult Save(JsonNode? document, string ifMatch)
    {
        lock (gate)
        {
            return SaveUnlocked(document, ifMatch, migrate: false);
        }
    }

    /// <summary>
    /// Replaces the workspace with <paramref name="document"/>, whatever it was (spec §6.2's import). A file exported by an
    /// older console is stepped up first, as a saved one is on read, so an export outlives the version it was made at.
    /// </summary>
    public SaveResult Replace(JsonNode? document)
    {
        lock (gate)
        {
            return SaveUnlocked(document, ifMatch: null, migrate: true);
        }
    }

    private SaveResult SaveUnlocked(JsonNode? document, string? ifMatch, bool migrate)
    {
        string json = "";
        string? problem;

        try
        {
            JsonNode? node = migrate ? Migrate(document) : document;
            problem = WorkspaceSchema.Validate(node, version);
            json = problem is null ? node!.ToJsonString() : "";
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            // JsonNode reads lazily: a key given twice or half a surrogate pair is found here, not where it was parsed.
            problem = $"The document cannot be read: {e.Message}";
        }

        if (problem is not null)
        {
            return new SaveResult(SaveOutcome.Invalid, null, problem);
        }

        WorkspaceSnapshot current = ReadUnlocked();

        // Before the etag: a tab that read the default before a newer console wrote the file would otherwise match it.
        if (current.Newer is not null)
        {
            return new SaveResult(SaveOutcome.Newer, null, current.Newer);
        }

        if (ifMatch is not null && !string.Equals(ifMatch, current.Etag, StringComparison.Ordinal))
        {
            return new SaveResult(SaveOutcome.Stale, current, null);
        }

        Write(json);

        return new SaveResult(SaveOutcome.Saved, Snapshot(json), null);
    }

    private WorkspaceSnapshot ReadUnlocked()
    {
        if (!File.Exists(FilePath))
        {
            return Snapshot(WorkspaceDefaults.Document(version).ToJsonString());
        }

        string text = File.ReadAllText(FilePath, Utf8);

        try
        {
            JsonNode? parsed = JsonNode.Parse(text);

            // The operator's current layout, not a corrupt file: moved aside, the first older build run would lose it.
            if (NewerVersion(parsed) is int found)
            {
                string why = $"{FilePath} was written by a newer console (workspace version {found}; "
                    + $"this one reads up to {version}). It is left as it is, and nothing is saved over it.";

                return Snapshot(WorkspaceDefaults.Document(version).ToJsonString()) with { Newer = why };
            }

            JsonNode? node = Migrate(parsed);
            string? problem = WorkspaceSchema.Validate(node, version);

            if (problem is null)
            {
                return Snapshot(node!.ToJsonString());
            }

            return KeepAside(problem);
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException or FormatException)
        {
            return KeepAside(e.Message);
        }
    }

    private int? NewerVersion(JsonNode? node) =>
        node is JsonObject workspace && workspace["version"] is JsonValue v && v.TryGetValue(out int found)
            && found > version ? found : null;

    // An older document is stepped up. On read a newer one is caught before this and one that is no workspace is kept
    // aside; on import both pass through unchanged for Validate to refuse.
    private JsonNode? Migrate(JsonNode? node)
    {
        if (node is not JsonObject workspace || workspace["version"] is not JsonValue v || !v.TryGetValue(out int found))
        {
            return node;
        }

        while (found >= 1 && found < version && found - 1 < steps.Count)
        {
            workspace = steps[found - 1](workspace);
            found++;
            workspace["version"] = found;
        }

        return workspace;
    }

    private WorkspaceSnapshot KeepAside(string why)
    {
        // The kept file may be the last copy of the operator's pages, so a name already taken gets a suffix, never an overwrite.
        string stem = Path.Combine(directory, $"workspace.unreadable-{time.GetUtcNow():yyyyMMddTHHmmssfff}");
        string aside = $"{stem}.json";

        for (int n = 2; File.Exists(aside); n++)
        {
            aside = $"{stem}-{n}.json";
        }

        File.Move(FilePath, aside);
        if (log is not null)
        {
            LogKeptAside(log, FilePath, why, aside);
        }

        return Snapshot(WorkspaceDefaults.Document(version).ToJsonString()) with { KeptAside = aside };
    }

    private void Write(string json)
    {
        Directory.CreateDirectory(directory);
        string temp = Path.Combine(directory, $"workspace.json.{Guid.NewGuid():N}.tmp");

        try
        {
            File.WriteAllText(temp, json, Utf8);
            File.Move(temp, FilePath, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "{File} could not be used ({Why}); it was moved to {Aside} and the default workspace is served")]
    private static partial void LogKeptAside(ILogger logger, string file, string why, string aside);

    private static WorkspaceSnapshot Snapshot(string json) =>
        new(json, $"\"{Convert.ToHexStringLower(SHA256.HashData(Utf8.GetBytes(json)))}\"");
}
