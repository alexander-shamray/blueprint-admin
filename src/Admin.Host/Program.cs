using System.Net;
using System.Text.Json.Serialization;
using Admin.Host.Api;
using Admin.Host.Assistant;
using Admin.Host.Broker;
using Admin.Host.Compose;
using Admin.Host.Config;
using Admin.Host.Fakes;
using Admin.Host.Frontend;
using Admin.Host.Identity;
using Admin.Host.Jobs;
using Admin.Host.Mail;
using Admin.Host.Platform;
using Admin.Host.Privacy;
using Admin.Host.Runbooks;
using Admin.Host.Scenario;
using Admin.Host.Security;
using Admin.Host.Stack;
using Admin.Host.Telemetry;
using Admin.Host.Trace;
using Admin.Host.Transcript;
using Admin.Host.Workspace;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Configuration.AddAdminSources(args);

// Last, so it beats every source above: preferHostingUrls pinned false keeps
// the code's loopback listener over any hosting url configuration names;
// LoopbackBind says why the other keys it pins are only best effort.
builder.Configuration.AddInMemoryCollection(LoopbackBind.PinnedHostingKeys);
builder.Services.Configure<AdminOptions>(builder.Configuration.GetSection(AdminOptions.Section));

// Relative BackendDir/FrontendDir must not resolve against the process's
// working directory: `dotnet run --project src/Admin.Host` from anywhere
// still finds the repo root, since build output always lands under
// artifacts/ (Directory.Build.props) beneath BlueprintAdmin.slnx.
string baseDir = RepoRoot.Find(AppContext.BaseDirectory) ?? Environment.CurrentDirectory;

// The sibling clones resolve from the main checkout: from a worktree under
// .claude/worktrees/, the worktree's own `..` is that directory. The web root
// below stays the worktree's, since it serves what this checkout built.
string clonesBase = RepoRoot.MainCheckout(baseDir);

// Options are read lazily, through IOptions, so that a test factory's
// configuration overrides are honoured wherever they are applied.
builder.Services.AddSingleton(sp => RepoPaths.From(sp.GetRequiredService<IOptions<AdminOptions>>().Value, clonesBase));

// The adopter's manifest resolves as the clones do, and is read once: a refused one leaves the platform's rows alone.
// Against a stack, Compose then reads the files it names (adopter manifest design §5.7); the fakes have none (§8).
builder.Services.AddSingleton(sp =>
{
    AdminOptions options = sp.GetRequiredService<IOptions<AdminOptions>>().Value;
    ManifestLoad load = AdopterManifest.Load(options, clonesBase);

    return new StackServices(options.FakePlatform ? load : ComposeModelCheck.CheckAsync(
        load,
        sp.GetRequiredService<ProcessRunner>(),
        sp.GetRequiredService<RepoPaths>(),
        sp.GetRequiredService<TimeProvider>(),
        CancellationToken.None).GetAwaiter().GetResult());
});

// Loopback by construction: there is no setting that binds anything else,
// because the host holds realm passwords and can wipe volumes (spec §8). The
// default builder loads Kestrel:Endpoints from configuration and Kestrel adds
// those beside a code-backed listener, so that loader is replaced with an
// empty one first; the hosting urls are pinned above, and the bound addresses
// are checked once the server has started, below.
builder.WebHost.ConfigureKestrel((context, kestrel) =>
{
    kestrel.Configure(new ConfigurationBuilder().Build());
    kestrel.Listen(IPAddress.Loopback, context.Configuration.GetValue($"{AdminOptions.Section}:Port", 5300));
});

// Host filtering is the DNS-rebinding half of the loopback defence, so its
// names are pinned here too: the default builder fills AllowedHosts from
// configuration only when code leaves it empty, and configuration could say *.
builder.Services.AddSingleton(_ => PhoneAccess.FromEnvironment());
builder.Services.AddOptions<HostFilteringOptions>().Configure<PhoneAccess>((hosts, phone) =>
    hosts.AllowedHosts = phone.Host is { } name
        ? [.. LoopbackOriginGuard.LoopbackHosts, name]
        : [.. LoopbackOriginGuard.LoopbackHosts]);

builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(json => json.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<JobRegistry>();

// Off unless Admin:Record asks; the fixture directory resolves against this
// checkout, as the web root does, since its recordings are this checkout's.
builder.Services.AddSingleton(sp => FixtureRecorder.From(
    sp.GetRequiredService<IOptions<AdminOptions>>().Value,
    baseDir,
    sp.GetRequiredService<ILoggerFactory>().CreateLogger<FixtureRecorder>()));

// Both runners are registered; which one IProcessRunner resolves to is
// decided from options at resolve time, for the same reason RepoPaths is.
// Whichever it is, the transcript wraps it, so a fake run is transcribed too.
builder.Services.AddSingleton<OperatorTranscript>();
builder.Services.AddSingleton<ProcessRunner>();
builder.Services.AddSingleton<FakeStack>();
builder.Services.AddSingleton(sp => FakePlatformScripts.Script(
    new FakeProcessRunner(sp.GetRequiredService<JobRegistry>()),
    sp.GetRequiredService<RepoPaths>(),
    sp.GetRequiredService<FakeStack>(),
    sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<StackServices>(),
    sp.GetRequiredService<IOptions<AdminOptions>>().Value.SqlPassword));
builder.Services.AddSingleton<IProcessRunner>(sp => new TranscribingProcessRunner(
    sp.GetRequiredService<IOptions<AdminOptions>>().Value.FakePlatform ? sp.GetRequiredService<FakeProcessRunner>()
    : sp.GetRequiredService<FixtureRecorder>().On ? new RecordingProcessRunner(
        sp.GetRequiredService<ProcessRunner>(),
        sp.GetRequiredService<FixtureRecorder>(),
        sp.GetRequiredService<RepoPaths>())
    : sp.GetRequiredService<ProcessRunner>(),
    sp.GetRequiredService<OperatorTranscript>()));

builder.Services.AddSingleton<ComposeService>();
builder.Services.AddSingleton<ComposeGate>();
builder.Services.AddSingleton<WorkstationDoctor>();
builder.Services.AddSingleton<DeviceReads>();
builder.Services.AddSingleton<LoadRunService>();

// The stress run leaves the stack idle for run-locally.md's minute after its up. FakePlatform has no live stack to quieten
// and the smoke cannot wait a minute, so it waits none, its summary is the hand-written one rather than a file in the clone, and
// the services its override changes are the ones its ps labels, since the smoke has no clone to read the override from.
builder.Services.AddSingleton(sp => new StressRunService(
    sp.GetRequiredService<IProcessRunner>(),
    sp.GetRequiredService<ComposeGate>(),
    sp.GetRequiredService<JobRegistry>(),
    sp.GetRequiredService<RepoPaths>(),
    sp.GetRequiredService<IOptions<AdminOptions>>(),
    sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<IOptions<AdminOptions>>().Value.FakePlatform ? TimeSpan.Zero : StressRunService.Settle,
    sp.GetRequiredService<IOptions<AdminOptions>>().Value.FakePlatform ? StressRunRecordings.ReadSummary : StressRunService.ReadSummary,
    sp.GetRequiredService<IOptions<AdminOptions>>().Value.FakePlatform ? _ => FakePlatformScripts.OverrideServices : StressRunService.ReadOverride));

// The lease's journal lives beside the baselines under Admin:DataDir, where a restart finds it. FakePlatform writes nothing a
// real incident could need, and each fake host takes a journal of its own, so two test hosts never read each other's lease.
builder.Services.AddSingleton(sp =>
{
    AdminOptions o = sp.GetRequiredService<IOptions<AdminOptions>>().Value;
    string journal = o.FakePlatform
        ? Path.Combine(Path.GetTempPath(), "blueprint-admin-fake", $"scenario-lease-{Guid.NewGuid():N}.json")
        : Path.Combine(Path.GetFullPath(o.DataDir, clonesBase), "scenario-lease.json");

    return new ScenarioLeaseService(
        sp.GetRequiredService<ComposeService>(),
        sp.GetRequiredService<ComposeGate>(),
        journal,
        sp.GetRequiredService<TimeProvider>(),
        sp.GetRequiredService<ILogger<ScenarioLeaseService>>());
});
builder.Services.AddHostedService<LeaseReconciler>();
builder.Services.AddSingleton<LogFollower>();
builder.Services.AddSingleton<BrokerService>();
builder.Services.AddSingleton<PlatformMapService>();

// A rebuild's journal lives beside the lease's, where a restart finds it; FakePlatform's is the host's own, as the
// lease's is.
builder.Services.AddSingleton(sp =>
{
    AdminOptions o = sp.GetRequiredService<IOptions<AdminOptions>>().Value;

    return new RebuildJournal(o.FakePlatform
        ? Path.Combine(Path.GetTempPath(), "blueprint-admin-fake", $"bff-rebuild-{Guid.NewGuid():N}.journal")
        : Path.Combine(Path.GetFullPath(o.DataDir, clonesBase), "bff-rebuild.journal"));
});
builder.Services.AddSingleton<ProjectionRebuildService>();
builder.Services.AddHostedService<RebuildReconciler>();

// A record file is the last copy of a message the tool took, so it lives under Admin:DataDir beside the baselines.
// FakePlatform writes nothing a real incident could need, so its runs go under the temp directory instead.
builder.Services.AddSingleton(sp =>
{
    AdminOptions o = sp.GetRequiredService<IOptions<AdminOptions>>().Value;
    string recordDir = o.FakePlatform
        ? Path.Combine(Path.GetTempPath(), "blueprint-admin-fake", "dead-letters")
        : Path.Combine(Path.GetFullPath(o.DataDir, clonesBase), "dead-letters");

    return new DeadLetterService(
        sp.GetRequiredService<ComposeService>(),
        sp.GetRequiredService<IProcessRunner>(),
        sp.GetRequiredService<JobRegistry>(),
        sp.GetRequiredService<RepoPaths>(),
        recordDir,
        sp.GetRequiredService<TimeProvider>());
});
builder.Services.AddHostedService<DeadLetterPasswordReconciler>();

// The runbooks are read from the sibling clone, never copied; FakePlatform has no clone to read, so it replays three of them.
builder.Services.AddSingleton(sp => new GameDayService(
    sp.GetRequiredService<IProcessRunner>(),
    sp.GetRequiredService<ComposeGate>(),
    sp.GetRequiredService<RepoPaths>(),
    sp.GetRequiredService<IOptions<AdminOptions>>().Value.FakePlatform
        ? RunbookRecordings.Markdown
        : GameDayService.ReadFromClone(sp.GetRequiredService<RepoPaths>()),
    sp.GetRequiredService<TimeProvider>()));

// PlatformProbe is a typed client, so each readiness poll resolves a fresh one rather than the
// singleton holding one HttpClient for the host's life.
builder.Services.AddSingleton(sp => new ResetService(
    sp.GetRequiredService<ComposeService>(),
    sp.GetRequiredService<ComposeGate>(),
    cancellationToken => sp.GetRequiredService<PlatformProbe>().ProbeAsync(cancellationToken),
    sp.GetRequiredService<JobRegistry>(),
    sp.GetRequiredService<RepoPaths>(),
    sp.GetRequiredService<TimeProvider>()));

// In FakePlatform mode the frontend clone may not exist at all, and its npm
// start is a recording, so the node_modules check would refuse for nothing.
// The same reading serves Start and the doctor's "Frontend install" row.
builder.Services.AddSingleton<InstallReader>(sp =>
    sp.GetRequiredService<IOptions<AdminOptions>>().Value.FakePlatform
        ? FrontendInstall.Replayed
        : FrontendInstall.Read);

builder.Services.AddSingleton(sp => new FrontendSupervisor(
    sp.GetRequiredService<IProcessRunner>(),
    sp.GetRequiredService<RepoPaths>(),
    sp.GetRequiredService<InstallReader>()));

// The fake gateway's orders outlive the handlers the client factory rotates, so they advance across them.
builder.Services.AddSingleton(sp => new FakeOrders(
    sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<FakeStack>()));

builder.Services.AddHttpClient<PlatformProbe>().ConfigurePrimaryHttpMessageHandler(sp =>
    sp.GetRequiredService<IOptions<AdminOptions>>().Value.FakePlatform
        ? new FakePlatformHandler(
            sp.GetRequiredService<IOptions<AdminOptions>>().Value,
            sp.GetRequiredService<FakeOrders>())
        : Ipv4FirstConnect.Handler());

// One client for Keycloak, the OpenAPI documents and the proxy. No redirects and no cookies: a
// 302 or a Set-Cookie from the platform is part of the answer the proxy shows, not something to
// act on (spec §5.7). The token cache and the catalog cache live in singletons, so the client is
// created once for them rather than injected as a typed client.
builder.Services.AddHttpClient("platform")
    .ConfigurePrimaryHttpMessageHandler(sp =>
        sp.GetRequiredService<IOptions<AdminOptions>>().Value is { FakePlatform: true } fake
            ? new FakePlatformHandler(fake, sp.GetRequiredService<FakeOrders>(), sp.GetRequiredService<StackServices>())
            : Ipv4FirstConnect.Handler(h =>
            {
                h.AllowAutoRedirect = false;
                h.UseCookies = false;
            }))
    .AddHttpMessageHandler(sp => new RecordingHandler(
        sp.GetRequiredService<FixtureRecorder>(),
        sp.GetRequiredService<IOptions<AdminOptions>>()));

builder.Services.AddSingleton(sp => new TokenService(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient("platform"),
    sp.GetRequiredService<IOptions<AdminOptions>>(),
    sp.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton(sp =>
{
    AdminOptions o = sp.GetRequiredService<IOptions<AdminOptions>>().Value;

    return o.FakePlatform
        ? FakeOpenApi.Baselines
        : new OpenApiBaselines(Path.GetFullPath(o.DataDir, clonesBase), sp.GetRequiredService<TimeProvider>());
});
builder.Services.AddSingleton(sp => new ApiCatalog(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient("platform"),
    sp.GetRequiredService<TokenService>(),
    sp.GetRequiredService<IOptions<AdminOptions>>(),
    sp.GetRequiredService<OpenApiBaselines>(),
    sp.GetRequiredService<StackServices>()));
builder.Services.AddSingleton(sp => new GrafanaClient(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient("platform"),
    sp.GetRequiredService<IOptions<AdminOptions>>()));
builder.Services.AddSingleton(sp => new MailSinkClient(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient("platform"),
    sp.GetRequiredService<IOptions<AdminOptions>>()));
builder.Services.AddSingleton<EventTraceService>();
builder.Services.AddSingleton<ReviewFlagService>();
builder.Services.AddSingleton<TelemetryHealthService>();
builder.Services.AddSingleton<OutboxSignalsService>();
builder.Services.AddSingleton<AlertStripService>();
builder.Services.AddSingleton(sp => new RequestProxy(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient("platform"),
    sp.GetRequiredService<TokenService>(),
    sp.GetRequiredService<IOptions<AdminOptions>>(),
    sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<OperatorTranscript>(),
    sp.GetRequiredService<StackServices>()));

builder.Services.AddSingleton(sp => new ProductImageUploader(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient("platform"),
    sp.GetRequiredService<IOptions<AdminOptions>>(),
    sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<OperatorTranscript>()));

// The operator's pages live under Admin:DataDir too. FakePlatform takes a temp directory of its own per host, so a smoke
// run or a test host never reads, or writes over, a real workspace or another host's.
builder.Services.AddSingleton(sp =>
{
    AdminOptions o = sp.GetRequiredService<IOptions<AdminOptions>>().Value;
    string workspaceDir = o.FakePlatform
        ? Path.Combine(Path.GetTempPath(), "blueprint-admin-fake", $"workspace-{Guid.NewGuid():N}")
        : Path.GetFullPath(o.DataDir, clonesBase);

    return new WorkspaceStore(
        workspaceDir,
        sp.GetRequiredService<TimeProvider>(),
        sp.GetRequiredService<ILogger<WorkspaceStore>>());
});

builder.Services.AddSingleton(sp => new AdminRedactor(
    sp.GetRequiredService<IOptions<AdminOptions>>().Value,
    sp.GetRequiredService<DeadLetterService>()));

// The read tools are the assistant's view of the console's reads (AI assistant design §6.2). PlatformProbe is a typed
// client, so each read resolves a fresh one, as ResetService's polls do.
builder.Services.AddSingleton(sp => new AdminReadTools(
    sp.GetRequiredService<ComposeService>(),
    sp.GetRequiredService<FrontendSupervisor>(),
    () => sp.GetRequiredService<PlatformProbe>(),
    sp.GetRequiredService<ScenarioLeaseService>(),
    sp.GetRequiredService<LoadRunService>(),
    sp.GetRequiredService<StressRunService>(),
    sp.GetRequiredService<AlertStripService>(),
    sp.GetRequiredService<BrokerService>(),
    sp.GetRequiredService<LogFollower>(),
    sp.GetRequiredService<EventTraceService>(),
    sp.GetRequiredService<ApiCatalog>(),
    sp.GetRequiredService<GameDayService>(),
    sp.GetRequiredService<StackServices>(),
    sp.GetRequiredService<AdminRedactor>()));

// The platform's GET operations as tools (AI assistant design §6.5), read through the same proxy and tokens as the API screen.
builder.Services.AddSingleton(sp => new PlatformReadTools(
    sp.GetRequiredService<ApiCatalog>(),
    sp.GetRequiredService<RequestProxy>(),
    sp.GetRequiredService<TokenService>(),
    sp.GetRequiredService<IOptions<AdminOptions>>(),
    sp.GetRequiredService<AdminReadTools>(),
    sp.GetRequiredService<StackServices>(),
    sp.GetRequiredService<AdminRedactor>()));

// The assistant is decided once, from options: off builds no provider and resolves no credential (AI assistant design
// §9.1), so the providers, the redactor and the read tools are handed over as factories the runtime calls only when it
// is on, and the Anthropic provider only when the provider is `anthropic`.
builder.Services.AddSingleton(sp => new AssistantRuntime(
    sp.GetRequiredService<IOptions<AdminOptions>>().Value,
    sp.GetRequiredService<IConfiguration>(),
    () => new FakeAssistantProvider(),
    () => AnthropicProviderFactory.Create(
        sp.GetRequiredService<IOptions<AdminOptions>>().Value.Assistant,
        sp.GetRequiredService<TimeProvider>(),
        sp.GetRequiredService<ILogger<AssistantRuntime>>()),
    sp.GetRequiredService<AdminRedactor>,
    () => [sp.GetRequiredService<AdminReadTools>(), sp.GetRequiredService<PlatformReadTools>()],
    sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<ILogger<AssistantRuntime>>(),
    sp.GetRequiredService<StackServices>()));

WebApplication app = builder.Build();

// Resolve once so a wrong directory, or a recording of the fakes, fails
// startup with the key to fix.
_ = app.Services.GetRequiredService<RepoPaths>();
_ = app.Services.GetRequiredService<FixtureRecorder>();
AdopterManifest.Log(app.Services.GetRequiredService<StackServices>().Manifest, app.Logger);
_ = app.Services.GetRequiredService<AssistantRuntime>();

// The SPA build lands under this repository-root-relative directory
// (Admin:WebRoot, angular.json's outputPath) regardless of the process's
// working directory or environment: Playwright starts the host from
// src/Admin.Web without ASPNETCORE_ENVIRONMENT=Development, where the
// default content-root "wwwroot" resolution would be wrong. When there is no
// build yet the directory does not exist, so static files and the fallback
// below are skipped entirely and the API is unaffected — PhysicalFileProvider
// throws on a missing root.
string webRootPath = Path.GetFullPath(app.Services.GetRequiredService<IOptions<AdminOptions>>().Value.WebRoot, baseDir);
IFileProvider? spaFiles = Directory.Exists(webRootPath) ? new PhysicalFileProvider(webRootPath) : null;

// Its inline scripts' hashes are read from the build's index.html (spec §8).
ContentSecurityPolicy policy = new(spaFiles);

// First, so every response carries them, an error page included: no page may frame the console (spec §8).
app.UseFramingProtection(policy);
app.UseExceptionHandler();
app.UseStatusCodePages();

// Before static files and endpoints: a cross-site page must not be able to
// drive /api even though it cannot read the answer (spec §8).
app.UseLoopbackOriginGuard(
    app.Services.GetRequiredService<PhoneAccess>(),
    app.Services.GetRequiredService<AdminRedactor>());

if (spaFiles is not null)
{
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = spaFiles });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = spaFiles });
}

app.MapConfig();
app.MapJobs();
app.MapStack();
app.MapFrontend();
app.MapIdentity();
app.MapApi();
app.MapBroker();
app.MapPlatformMap();
app.MapRunbooks();
app.MapErasure();
app.MapMail();
app.MapTrace();
app.MapReview();
app.MapScenarioExport();
app.MapTelemetry();
app.MapTranscript();
app.MapWorkspace();
app.MapAssistant();

// MapFallbackToFile's route has no literal segments, so without this it
// would also catch an unmatched /api/nope (it has no dot, so it passes the
// :nonfile constraint too) and serve index.html for it. This catch-all has a
// literal "api" segment, which endpoint routing always prefers over the
// fallback's, so a real /api/* route above still wins and only a truly
// unknown one lands here as a genuine 404.
app.Map("/api/{**catchAll}", () => Results.NotFound());

if (spaFiles is not null)
{
    // Not short-circuited, which would serve the page from inside routing, before the guard judges the request.
    app.MapFallbackToFile("index.html", new StaticFileOptions { FileProvider = spaFiles });
}

await app.StartAsync();

// The bind as Kestrel made it, not as configured: an address off loopback stops
// the host before it serves on it any longer than the start took.
IReadOnlyList<string> wide = LoopbackBind.NonLoopback(app.Urls);
if (wide.Count > 0)
{
    await app.StopAsync();

    throw new InvalidOperationException($"The console binds loopback only (spec §8), but it was bound to {string.Join(", ", wide)}.");
}

await app.WaitForShutdownAsync();
await app.DisposeAsync();

/// <summary>Visible to WebApplicationFactory in the test project.</summary>
public partial class Program;
