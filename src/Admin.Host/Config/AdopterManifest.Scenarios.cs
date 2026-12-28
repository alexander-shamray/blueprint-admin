using System.Text.Json;
using System.Text.RegularExpressions;
using Admin.Host.Runbooks;

namespace Admin.Host.Config;

/// <summary>
/// A scenario of the adopter's (adopter manifest design §4.7) as the manifest writes it, with every failure the
/// checks of §5.8 found in it: one with none can be run, and one with any is listed with them and cannot (§6.2).
/// <see cref="Steps"/> is the steps array as written, null where there is none.
/// </summary>
public sealed record ManifestScenario(
    string? Name,
    string? Title,
    string? Intro,
    string? Owner,
    JsonElement? Steps,
    IReadOnlyList<string> Errors);

/// <summary>The scenarios of §4.7 and their checks (§5.8), each of which refuses that scenario alone.</summary>
public static partial class AdopterManifest
{
    public const int MaxScenarios = 16;

    public const int MaxSteps = 32;

    public const int MaxIntro = 1024;

    public const int MaxStepId = 32;

    public const int MaxWithin = 600;

    private static readonly string[] ScenarioKeys = ["name", "title", "intro", "owner", "steps"];

    private static readonly string[] CallKeys =
        ["id", "kind", "operation", "as", "set", "path", "query", "expect", "save"];

    private static readonly string[] ProcessWaitKeys = ["id", "kind", "process", "state", "within"];

    private static readonly string[] OperationWaitKeys =
        ["id", "kind", "operation", "as", "path", "query", "expect", "field", "equals", "within"];

    private static readonly string[] CauseKeys = ["id", "kind", "runbook", "phase", "within"];

    private static readonly string[] RestoreKeys = ["id", "kind", "runbook", "within"];

    private static readonly string[] ValueKeys = ["value", "from"];

    private static readonly string[] SetKeys = ["field", "value", "from"];

    /// <summary>
    /// §5.8: each scenario on its own, once the manifest has passed every other check; a failure refuses its scenario
    /// and nothing else, and a name another scenario has is a clash.
    /// </summary>
    private static List<ManifestScenario> ScenariosOf(JsonElement array, IReadOnlyList<ManifestProcess> processes)
    {
        List<ManifestScenario> scenarios = [];
        HashSet<string> names = new(StringComparer.Ordinal);
        int index = 0;

        foreach (JsonElement element in array.EnumerateArray())
        {
            string where = $"scenarios[{index++}]";
            List<string> errors = [];
            ManifestScenario scenario = ScenarioOf(element, where, processes, errors);

            if (scenario.Name is { } name && !names.Add(name))
            {
                errors.Add($"{where} is named '{name}', as an earlier scenario of the manifest is.");
            }

            scenarios.Add(scenario with { Errors = errors });
        }

        return scenarios;
    }

    // §4.7 and §5.8: one scenario's shape, then what its steps say of one another.
    private static ManifestScenario ScenarioOf(
        JsonElement element,
        string where,
        IReadOnlyList<ManifestProcess> processes,
        List<string> errors)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{where} is not an object.");

            return new ManifestScenario(null, null, null, null, null, errors);
        }

        Dictionary<string, JsonElement> fields = Fields(element, where, ScenarioKeys, errors);
        string? name = Text(fields, "name", where, required: true, errors);
        string? title = Text(fields, "title", where, required: true, errors);
        string? intro = Text(fields, "intro", where, required: true, errors, MaxIntro);
        string? owner = Text(fields, "owner", where, required: true, errors);
        IdentifierOnly(name, $"{where}.name", errors);
        JsonElement? steps = null;
        List<StepRow> rows = [];

        if (!fields.TryGetValue("steps", out JsonElement array))
        {
            errors.Add($"{where} has no steps.");
        }
        else if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() is 0 or > MaxSteps)
        {
            errors.Add($"{where}.steps is not an array of 1 to {MaxSteps} steps.");
        }
        else
        {
            steps = array.Clone();
            int index = 0;

            foreach (JsonElement step in array.EnumerateArray())
            {
                rows.Add(StepOf(step, $"{where}.steps[{index++}]", errors));
            }

            StepsAgree(rows, where, processes, errors);
        }

        return new ManifestScenario(name, title, intro, owner, steps, errors);
    }

    // §4.7: a step holds its kind's fields and no other kind's; a wait holds a process's or an operation's, never both.
    private static StepRow StepOf(JsonElement element, string where, List<string> errors)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{where} is not an object.");

            return new StepRow(where, null, null, [], [], null);
        }

        string? kind = element.TryGetProperty("kind", out JsonElement k) && k.ValueKind == JsonValueKind.String
            ? k.GetString()
            : null;
        bool onProcess = element.TryGetProperty("process", out _) || element.TryGetProperty("state", out _);
        string[]? keys = kind switch
        {
            "call" => CallKeys,
            "wait" => onProcess ? ProcessWaitKeys : OperationWaitKeys,
            "cause" => CauseKeys,
            "restore" => RestoreKeys,
            _ => null,
        };

        if (keys is null)
        {
            errors.Add($"{where}.kind is not call, wait, cause or restore.");

            return new StepRow(where, null, null, [], [], null);
        }

        string context = kind == "wait" ? $"{where} (a wait on {(onProcess ? "a process" : "an operation")})" : where;
        Dictionary<string, JsonElement> fields = Fields(element, context, keys, errors);
        string? id = Text(fields, "id", where, required: true, errors, MaxStepId);
        IdentifierOnly(id, $"{where}.id", errors);
        List<string> froms = [];
        List<string> saves = [];
        string? process = null;
        string? runbook = null;

        switch (kind)
        {
            case "call":
                Operation(fields, where, errors, froms);
                SetOf(fields, where, errors, froms);
                SaveOf(fields, where, errors, saves);
                break;
            case "wait" when onProcess:
                process = Text(fields, "process", where, required: true, errors);
                _ = Text(fields, "state", where, required: true, errors);
                Within(fields, where, errors);
                break;
            case "wait":
                Operation(fields, where, errors, froms);
                _ = PathOf(fields, "field", where, required: true, errors);
                Literal(fields, "equals", where, required: true, errors);
                Within(fields, where, errors);
                break;
            default:
                runbook = Text(fields, "runbook", where, required: true, errors);

                if (runbook is not null && !GameDayService.IsRunbookName(runbook))
                {
                    errors.Add($"{where}.runbook '{runbook}' is not a runbook's name.");
                }

                if (Text(fields, "phase", where, required: false, errors) is { } phase && !Token().IsMatch(phase))
                {
                    errors.Add($"{where}.phase '{phase}' is not letters, digits, '.', '_' and '-'.");
                }

                Within(fields, where, errors);
                break;
        }

        return new StepRow(id ?? where, id is null ? null : kind, process, froms, saves, runbook);
    }

    // §4.7: what a call and an operation wait share: the operation, who sends it, its parameters and the status it
    // must answer.
    private static void Operation(
        Dictionary<string, JsonElement> fields,
        string where,
        List<string> errors,
        List<string> froms)
    {
        if (Text(fields, "operation", where, required: true, errors) is { } operation
            && (operation.Split(':') is not [var source, var id] || !Token().IsMatch(source) || !Token().IsMatch(id)))
        {
            errors.Add($"{where}.operation '{operation}' is not a catalogue id, <source>:<operationId>.");
        }

        if (Text(fields, "as", where, required: false, errors) is { } user && !UserName().IsMatch(user))
        {
            errors.Add($"{where}.as '{user}' is not letters, digits, '.', '_', '@' and '-'.");
        }

        Parameters(fields, "path", where, errors, froms);
        Parameters(fields, "query", where, errors, froms);

        if (fields.TryGetValue("expect", out JsonElement expect)
            && (expect.ValueKind != JsonValueKind.Number
                || !expect.TryGetInt32(out int status)
                || status is < 100 or > 599))
        {
            errors.Add($"{where}.expect is not a status from 100 to 599.");
        }
    }

    // §4.7: a path or query parameter by name, each a value or a value an earlier step saved.
    private static void Parameters(
        Dictionary<string, JsonElement> fields,
        string key,
        string where,
        List<string> errors,
        List<string> froms)
    {
        if (!fields.TryGetValue(key, out JsonElement parameters))
        {
            return;
        }

        if (parameters.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{where}.{key} is not an object.");

            return;
        }

        foreach (JsonProperty parameter in parameters.EnumerateObject())
        {
            string at = $"{where}.{key}.{parameter.Name}";

            if (parameter.Name.Length is 0 or > MaxString)
            {
                errors.Add(
                    $"{where}.{key} names a parameter of {parameter.Name.Length} characters; "
                    + $"it takes 1 to {MaxString}.");
            }
            else if (parameter.Value.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"{at} is not an object holding a value or a from.");
            }
            else
            {
                ValueOrFrom(Fields(parameter.Value, at, ValueKeys, errors), at, errors, froms);
            }
        }
    }

    // §4.7: each set entry writes one field of the body, to a value or a value an earlier step saved.
    private static void SetOf(
        Dictionary<string, JsonElement> fields,
        string where,
        List<string> errors,
        List<string> froms)
    {
        if (!fields.TryGetValue("set", out JsonElement set))
        {
            return;
        }

        if (set.ValueKind != JsonValueKind.Array)
        {
            errors.Add($"{where}.set is not an array.");

            return;
        }

        int index = 0;

        foreach (JsonElement entry in set.EnumerateArray())
        {
            string at = $"{where}.set[{index++}]";

            if (entry.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"{at} is not an object.");

                continue;
            }

            Dictionary<string, JsonElement> entryFields = Fields(entry, at, SetKeys, errors);

            if (PathOf(entryFields, "field", at, required: true, errors) is "")
            {
                errors.Add($"{at}.field is empty; a set writes a member, never the whole body.");
            }

            ValueOrFrom(entryFields, at, errors, froms);
        }
    }

    // §4.7: save maps a name to a path into the answer's body.
    private static void SaveOf(
        Dictionary<string, JsonElement> fields,
        string where,
        List<string> errors,
        List<string> saves)
    {
        if (!fields.TryGetValue("save", out JsonElement save))
        {
            return;
        }

        if (save.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{where}.save is not an object.");

            return;
        }

        foreach (JsonProperty saved in save.EnumerateObject())
        {
            if (!SavedName().IsMatch(saved.Name) || saved.Name.Length > MaxString)
            {
                errors.Add(
                    $"{where}.save names '{saved.Name}', which is not a letter and then letters, digits and '_'.");
            }
            else if (saved.Value.ValueKind != JsonValueKind.String || !IsPath(saved.Value.GetString()!))
            {
                errors.Add($"{where}.save.{saved.Name} is not a path into the answer's body.");
            }
            else
            {
                saves.Add(saved.Name);
            }
        }
    }

    // §4.7: exactly one of a literal value and the name of a saved one.
    private static void ValueOrFrom(
        Dictionary<string, JsonElement> fields,
        string where,
        List<string> errors,
        List<string> froms)
    {
        bool value = fields.ContainsKey("value");

        if (value == fields.ContainsKey("from"))
        {
            string held = value ? "both a value and a from" : "neither a value nor a from";
            errors.Add($"{where} holds {held}; it takes one.");

            return;
        }

        if (value)
        {
            Literal(fields, "value", where, required: true, errors);
        }
        else if (Text(fields, "from", where, required: true, errors) is { } from)
        {
            if (SavedName().IsMatch(from))
            {
                froms.Add(from);
            }
            else
            {
                errors.Add($"{where}.from '{from}' is not a letter and then letters, digits and '_'.");
            }
        }
    }

    // §4.7: a JSON string, number, boolean or null, never an object or an array.
    private static void Literal(
        Dictionary<string, JsonElement> fields,
        string key,
        string where,
        bool required,
        List<string> errors)
    {
        if (!fields.TryGetValue(key, out JsonElement value))
        {
            if (required)
            {
                errors.Add($"{where} has no {key}.");
            }

            return;
        }

        if (value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
        {
            errors.Add($"{where}.{key} is not a string, number, boolean or null.");
        }
        else if (value.ValueKind == JsonValueKind.String && value.GetString()!.Length > MaxString)
        {
            errors.Add($"{where}.{key} is longer than {MaxString} characters.");
        }
    }

    // §4.7: a path into a JSON body, the empty one being the whole body.
    private static string? PathOf(
        Dictionary<string, JsonElement> fields,
        string key,
        string where,
        bool required,
        List<string> errors)
    {
        if (!fields.TryGetValue(key, out JsonElement value))
        {
            if (required)
            {
                errors.Add($"{where} has no {key}.");
            }

            return null;
        }

        if (value.ValueKind != JsonValueKind.String || !IsPath(value.GetString()!))
        {
            errors.Add($"{where}.{key} is not a path: up to 8 member names or indexes joined by '.'.");

            return null;
        }

        return value.GetString();
    }

    private static bool IsPath(string path) => path.Length <= MaxString && BodyPath().IsMatch(path);

    private static void Within(Dictionary<string, JsonElement> fields, string where, List<string> errors)
    {
        if (!fields.TryGetValue("within", out JsonElement within)
            || within.ValueKind != JsonValueKind.Number
            || !within.TryGetInt32(out int seconds)
            || seconds is < 1 or > MaxWithin)
        {
            errors.Add($"{where}.within is not a whole number of seconds from 1 to {MaxWithin}.");
        }
    }

    // §5.8, Consistent: each step named once; a from after the step that saves it; a process wait on a manifest
    // process, after the order is saved; every cause restored later, every restore caused earlier, and no runbook
    // caused twice.
    private static void StepsAgree(
        List<StepRow> rows,
        string where,
        IReadOnlyList<ManifestProcess> processes,
        List<string> errors)
    {
        HashSet<string> ids = new(StringComparer.Ordinal);
        HashSet<string> saved = new(StringComparer.Ordinal);
        HashSet<string> caused = new(StringComparer.Ordinal);
        HashSet<string> restored = new(StringComparer.Ordinal);

        foreach (StepRow row in rows.Where(r => r.Kind is not null))
        {
            string step = $"{where} step '{row.Id}'";

            if (!ids.Add(row.Id))
            {
                errors.Add($"{step} is named as an earlier step is.");
            }

            foreach (string from in row.Froms.Where(f => !saved.Contains(f)).Distinct(StringComparer.Ordinal))
            {
                errors.Add($"{step} takes '{from}', which no step before it saves.");
            }

            if (row.Process is { } process)
            {
                if (processes.FirstOrDefault(p => p.Name == process) is not { } named)
                {
                    errors.Add($"{step} waits on the process '{process}', which is no process of this manifest.");
                }
                else if (!saved.Contains(named.Key))
                {
                    errors.Add(
                        $"{step} waits on '{process}', whose id is '{named.Key}', which no step before it saves.");
                }
            }

            if (row.Kind == "cause" && row.Runbook is { } cause && !caused.Add(cause))
            {
                errors.Add($"{step} causes {cause}, which an earlier step causes already.");
            }

            if (row.Kind == "restore" && row.Runbook is { } restore)
            {
                if (!caused.Contains(restore))
                {
                    errors.Add($"{step} restores {restore}, which no step before it causes.");
                }

                restored.Add(restore);
            }

            saved.UnionWith(row.Saves);
        }

        foreach (string runbook in caused.Where(c => !restored.Contains(c)))
        {
            errors.Add($"{where} causes {runbook} and has no restore of it after the cause.");
        }
    }

    [GeneratedRegex(@"^[A-Za-z0-9._-]+\z")]
    private static partial Regex Token();

    [GeneratedRegex(@"^[A-Za-z0-9._@-]+\z")]
    private static partial Regex UserName();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*\z")]
    private static partial Regex SavedName();

    [GeneratedRegex(@"^(?:[A-Za-z0-9_-]+(?:\.[A-Za-z0-9_-]+){0,7})?\z")]
    private static partial Regex BodyPath();

    // One step as the consistency checks read it; Kind is null for a step whose id or kind could not be read.
    private sealed record StepRow(
        string Id,
        string? Kind,
        string? Process,
        IReadOnlyList<string> Froms,
        IReadOnlyList<string> Saves,
        string? Runbook);
}
