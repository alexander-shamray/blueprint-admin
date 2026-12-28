using System.Text.Json.Nodes;
using Admin.Host.Compose;
using Admin.Host.Config;
using Admin.Host.Fakes;
using Admin.Host.Jobs;
using Microsoft.Extensions.Time.Testing;
using Shouldly;

namespace Admin.Host.Tests.Config;

/// <summary>
/// The Compose files an adopter's manifest names (adopter manifest design §4.5): the load's checks of each file, the
/// <c>-f</c> list every Compose line then carries and nothing else it changes, and Compose's own reading of the merged
/// model at start (§5.7), with the invented adopter's loyalty overlay.
/// </summary>
public sealed class AdopterManifestComposeFilesTests : IAsyncDisposable
{
    private static readonly RepoPaths Paths =
        new("/repo/backend", "/repo/frontend", "/repo/backend/deploy/compose/docker-compose.yml");

    private static readonly string Base = $"compose -f {Paths.ComposeFile} ";

    private readonly string root = Directory.CreateTempSubdirectory("admin-manifest-compose-").FullName;
    private readonly FakeTimeProvider time = new();
    private readonly FakeProcessRunner runner;

    public AdopterManifestComposeFilesTests() => runner = new FakeProcessRunner(new JobRegistry(time));

    public async ValueTask DisposeAsync()
    {
        await runner.DisposeAsync();
        Directory.Delete(root, recursive: true);
    }

    private string ManifestPath => Path.Combine(root, "deploy", "console-manifest.json");

    private string Overlay(string relative)
    {
        string full = Path.GetFullPath(relative, Path.GetDirectoryName(ManifestPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, "services:\n  loyalty-api:\n    image: example.invalid/loyalty-api:1\n");

        return full;
    }

    private ManifestLoad Read(params JsonNode?[] files)
    {
        JsonObject manifest = AdopterManifestTests.Loyalty();
        manifest["composeFiles"] = new JsonArray(files);

        return AdopterManifest.Read(ManifestPath, manifest.ToJsonString(), new AdminOptions());
    }

    private static void ShouldRefuse(ManifestLoad load, string reason)
    {
        load.State.ShouldBe(ManifestState.Refused);
        load.ComposeFiles.ShouldBeEmpty();
        load.Errors.ShouldContain(
            e => e.Contains(reason, StringComparison.Ordinal),
            string.Join(Environment.NewLine, load.Errors));
    }

    [Fact]
    public void A_loaded_manifest_holds_its_files_whole_and_in_its_order()
    {
        string loyalty = Overlay("compose/loyalty.yml");
        string points = Overlay("compose/points.yaml");

        ManifestLoad load = Read("compose/loyalty.yml", "compose/points.yaml");

        load.State.ShouldBe(ManifestState.Loaded, string.Join(Environment.NewLine, load.Errors));
        load.ComposeFiles.ShouldBe([loyalty, points]);
    }

    [Fact]
    public void A_manifest_naming_no_files_adds_none()
    {
        AdopterManifest.Read(ManifestPath, AdopterManifestTests.Loyalty().ToJsonString(), new AdminOptions())
            .ComposeFiles.ShouldBeEmpty();
        Read().ComposeFiles.ShouldBeEmpty();
    }

    [Fact]
    public void Files_that_are_not_an_array_are_refused()
    {
        JsonObject manifest = AdopterManifestTests.Loyalty();
        manifest["composeFiles"] = "compose/loyalty.yml";

        ShouldRefuse(
            AdopterManifest.Read(ManifestPath, manifest.ToJsonString(), new AdminOptions()),
            "composeFiles is not an array");
    }

    [Fact]
    public void More_files_than_the_bound_are_refused()
    {
        JsonNode?[] files =
            [.. Enumerable.Range(0, AdopterManifest.MaxComposeFiles + 1).Select(i => $"compose/s{i}.yml")];

        foreach (JsonNode? file in files)
        {
            Overlay(file!.GetValue<string>());
        }

        ShouldRefuse(Read(files), $"a manifest names at most {AdopterManifest.MaxComposeFiles}");
    }

    [Fact]
    public void A_file_that_is_not_a_string_is_refused() =>
        ShouldRefuse(Read(JsonValue.Create(3)), "composeFiles[0] is not a string");

    [Fact]
    public void A_rooted_file_is_refused() =>
        ShouldRefuse(Read(Overlay("compose/loyalty.yml")), "is not relative to the manifest's directory");

    [Fact]
    public void A_file_outside_the_manifests_directory_is_refused()
    {
        Overlay("../elsewhere.yml");

        ShouldRefuse(Read("../elsewhere.yml"), "outside the manifest's directory");
    }

    [Fact]
    public void A_file_Compose_does_not_read_by_its_name_is_refused()
    {
        Overlay("compose/loyalty.json");

        ShouldRefuse(Read("compose/loyalty.json"), "does not end in .yml or .yaml");
    }

    [Fact]
    public void A_file_that_is_not_there_is_refused() =>
        ShouldRefuse(Read("compose/missing.yml"), "which does not exist");

    [Fact]
    public void A_file_named_twice_is_refused()
    {
        Overlay("compose/loyalty.yml");

        ShouldRefuse(Read("compose/loyalty.yml", "./compose/loyalty.yml"), "which the manifest names already");
    }

    [Fact]
    public void Every_Compose_line_adds_the_files_to_its_list_and_changes_nothing_else()
    {
        string loyalty = Overlay("compose/loyalty.yml");
        StackServices stack = new(Read("compose/loyalty.yml"));
        ComposeService compose = new(runner, Paths, time, stack);
        ComposeService platform = new(runner, Paths, time);

        foreach (ComposeService service in (ComposeService[])[platform, compose])
        {
            service.Up();
            service.Down(wipeVolumes: true);
            service.Stop("inventory-api");
            service.Start("inventory-api");
            service.Recreate("ordering-api", shortTimeouts: false);
            service.FollowLogs([]);
            service.Exec("rabbitmq", "rabbitmqctl", "list_queues");
        }

        IReadOnlyList<ProcessSpec> started = runner.Started;
        int each = started.Count / 2;

        for (int i = 0; i < each; i++)
        {
            started[each + i].Arguments.ShouldBe(
                [.. started[i].Arguments.Take(3), "-f", loyalty, .. started[i].Arguments.Skip(3)]);
        }

        started[each].Arguments.ShouldBe(
            ["compose", "-f", Paths.ComposeFile, "-f", loyalty, "--progress", "json", "up", "-d", "--wait"]);
    }

    [Fact]
    public void The_short_timeouts_file_comes_after_the_manifests()
    {
        string loyalty = Overlay("compose/loyalty.yml");
        ComposeService compose = new(runner, Paths, time, new StackServices(Read("compose/loyalty.yml")));

        compose.Recreate("ordering-api", shortTimeouts: true);

        runner.Started.Single().Arguments.ShouldBe(
        [
            "compose",
            "-f",
            Paths.ComposeFile,
            "-f",
            loyalty,
            "-f",
            ComposeService.ShortTimeoutsFile(Paths.ComposeFile),
            "up",
            "-d",
            "--no-deps",
            "--wait",
            "ordering-api",
        ]);
    }

    // A platform model as `config --format json` answers it, changed by the files where a test says so.
    private static string Model(Action<JsonObject>? change = null)
    {
        JsonObject model = new()
        {
            ["name"] = "commerce",
            ["services"] = new JsonObject
            {
                ["gateway"] = new JsonObject
                {
                    ["image"] = "gateway",
                    ["ports"] = new JsonArray(new JsonObject { ["target"] = 8080 }),
                },
                ["redis-cache"] = new JsonObject
                {
                    ["image"] = "redis",
                    ["volumes"] = new JsonArray(
                        Mount("/repo/backend/deploy/compose/redis/users.conf", "/usr/local/etc/redis/users.conf")),
                },
            },
            ["volumes"] = new JsonObject { ["sql-data"] = new JsonObject() },
        };
        change?.Invoke(model);

        return model.ToJsonString();
    }

    // A bind mount as Compose renders `source:target:ro` in its model.
    private static JsonObject Mount(string source, string target, bool readOnly = true) => new()
    {
        ["type"] = "bind",
        ["source"] = source,
        ["target"] = target,
        ["read_only"] = readOnly,
        ["bind"] = new JsonObject(),
    };

    private static void AddRedisMount(JsonObject model, JsonObject mount) =>
        model["services"]!["redis-cache"]!["volumes"]!.AsArray().Add(mount);

    private async Task<ManifestLoad> CheckAsync(string merged, int exit = 0)
    {
        string loyalty = Overlay("compose/loyalty.yml");
        runner
            .On("docker", Base + "config --format json", 0, Model())
            .On("docker", $"compose -f {Paths.ComposeFile} -f {loyalty} config --format json", exit, merged);

        return await ComposeModelCheck.CheckAsync(
            Read("compose/loyalty.yml"),
            runner,
            Paths,
            time,
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_model_the_files_only_add_to_loads()
    {
        // Compose may order a value's keys otherwise in the merged model; the gateway's are written reversed here.
        ManifestLoad load = await CheckAsync(Model(model =>
        {
            model["services"]!["gateway"] = new JsonObject
            {
                ["ports"] = new JsonArray(new JsonObject { ["target"] = 8080 }),
                ["image"] = "gateway",
            };
            model["services"]!["loyalty-api"] = new JsonObject { ["image"] = "loyalty" };
        }));

        load.State.ShouldBe(ManifestState.Loaded, string.Join(Environment.NewLine, load.Errors));
        load.ComposeFiles.ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData("services.gateway")]
    [InlineData("name")]
    [InlineData("volumes.sql-data")]
    public async Task A_model_the_files_change_is_refused(string changed)
    {
        ManifestLoad load = await CheckAsync(Model(model =>
        {
            switch (changed)
            {
                case "name":
                    model["name"] = "shop";
                    break;
                case "volumes.sql-data":
                    model["volumes"]!["sql-data"]!["external"] = true;
                    break;
                default:
                    model["services"]!["gateway"]!["ports"]![0]!["target"] = 9090;
                    break;
            }
        }));

        ShouldRefuse(load, $"composeFiles change the platform's {changed};");
    }

    [Fact]
    public async Task A_Redis_user_mounted_into_the_platforms_Redis_loads()
    {
        // ADR-288's mount, which Compose appends to the platform's own; the platform's is written last here.
        ManifestLoad load = await CheckAsync(Model(model =>
        {
            JsonArray mounts = model["services"]!["redis-cache"]!["volumes"]!.AsArray();
            JsonNode platform = mounts[0]!;
            mounts.Clear();
            mounts.Add(Mount("/abs/loyalty-redis.conf", "/usr/local/etc/redis/outside/loyalty.conf"));
            mounts.Add(platform);
        }));

        load.State.ShouldBe(ManifestState.Loaded, string.Join(Environment.NewLine, load.Errors));
    }

    [Theory]
    [InlineData("writable")]
    [InlineData("not a .conf")]
    [InlineData("below the directory")]
    [InlineData("a bare directory")]
    [InlineData("over the platform's users")]
    [InlineData("with a key changed")]
    public async Task A_Redis_change_other_than_a_user_mount_is_refused(string change)
    {
        ManifestLoad load = await CheckAsync(Model(model =>
        {
            const string Outside = "/usr/local/etc/redis/outside/";
            JsonObject redis = model["services"]!["redis-cache"]!.AsObject();

            switch (change)
            {
                case "writable":
                    AddRedisMount(model, Mount("/abs/loyalty-redis.conf", Outside + "loyalty.conf", readOnly: false));
                    break;
                case "not a .conf":
                    AddRedisMount(model, Mount("/abs/loyalty-redis.conf", Outside + "loyalty.sh"));
                    break;
                case "below the directory":
                    AddRedisMount(model, Mount("/abs/loyalty-redis.conf", Outside + "more/loyalty.conf"));
                    break;
                case "a bare directory":
                    AddRedisMount(model, Mount("/abs", Outside + ".conf"));
                    break;
                case "over the platform's users":
                    redis["volumes"]![0]!["source"] = "/abs/loyalty-redis.conf";
                    break;
                default:
                    AddRedisMount(model, Mount("/abs/loyalty-redis.conf", Outside + "loyalty.conf"));
                    redis["image"] = "redis:latest";
                    break;
            }
        }));

        ShouldRefuse(load, "composeFiles change the platform's services.redis-cache;");
    }

    [Fact]
    public async Task A_user_mount_on_a_service_other_than_Redis_is_refused()
    {
        ManifestLoad load = await CheckAsync(Model(model =>
            model["services"]!["gateway"]!["volumes"] = new JsonArray(
                Mount("/abs/loyalty-redis.conf", "/usr/local/etc/redis/outside/loyalty.conf"))));

        ShouldRefuse(load, "composeFiles change the platform's services.gateway;");
    }

    [Fact]
    public async Task Files_Compose_refuses_are_refused()
    {
        ManifestLoad load = await CheckAsync("", exit: 15);

        ShouldRefuse(load, "Compose refuses the platform's file with composeFiles after it");
    }

    [Fact]
    public async Task A_model_longer_than_a_jobs_default_ring_is_read_whole()
    {
        string loyalty = Overlay("compose/loyalty.yml");
        string[] platform = Lines(Model(model =>
        {
            for (int i = 0; i < 1000; i++)
            {
                model["services"]![$"worker-{i}"] = new JsonObject { ["image"] = "worker" };
            }
        }));
        platform.Length.ShouldBeGreaterThan(2000);
        runner
            .On("docker", Base + "config --format json", 0, platform)
            .On("docker", $"compose -f {Paths.ComposeFile} -f {loyalty} config --format json", 0, platform);

        ManifestLoad load = await ComposeModelCheck.CheckAsync(
            Read("compose/loyalty.yml"),
            runner,
            Paths,
            time,
            TestContext.Current.CancellationToken);

        load.State.ShouldBe(ManifestState.Loaded, string.Join(Environment.NewLine, load.Errors));

        // Compose prints its model over many lines; the other tests' one line never reaches a ring's bound.
        static string[] Lines(string model) =>
            JsonNode.Parse(model)!.ToJsonString(new() { WriteIndented = true }).ReplaceLineEndings("\n").Split('\n');
    }

    [Fact]
    public async Task A_manifest_with_no_files_runs_no_Compose()
    {
        ManifestLoad read = Read();

        (await ComposeModelCheck.CheckAsync(read, runner, Paths, time, TestContext.Current.CancellationToken))
            .ShouldBeSameAs(read);
        runner.Started.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_fakes_answer_every_line_with_the_files_in_its_list()
    {
        Overlay("compose/loyalty.yml");
        StackServices stack = new(Read("compose/loyalty.yml"));
        FakePlatformScripts.Script(runner, Paths, services: stack);

        ComposeStatus status =
            await new ComposeService(runner, Paths, time, stack).PsAsync(TestContext.Current.CancellationToken);

        status.Reachable.ShouldBeTrue();
        status.Services.ShouldContain(s => s.Service == "loyalty-api");
    }
}
