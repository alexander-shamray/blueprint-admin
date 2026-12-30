# The pin gate

**The claim: `Directory.Packages.props` is the only file that chooses a
package version, and NuGet restores from no feed a project file names.**
The packs the SDK downloads take their versions from the SDK `global.json`
names, and the properties and items by which a project chooses one instead
are refused below.
Central package management makes that the default and nothing more. A
project file evaluated after the pin file can set `VersionOverride`, turn
central management off for itself and take a `Version=`, add a feed, or
import a file that does any of these (#547). No deny in `.claude/settings.json`
and no guard keeps a session out of the pin file or a `.csproj`; this gate is
what refuses the version that would otherwise reach `main` past a review that
did not read for it.

## What it refuses

In every tracked MSBuild file, with every name read without regard to case,
as MSBuild reads it. That is every `*proj`, `*proj.user`, `.props` and
`.targets` at any depth, and every other tracked file MSBuild could import:
an import reaches a file of any name, but only one whose first element is
`<Project>`. So every tracked file is parsed from its bytes, as XmlReader
reads them (the byte-order mark, the declared encoding, UTF-16 told from its
first bytes), up to its first element and no further; one in UTF-32 or an
encoding the parser does not know, which XmlReader may, or whose root it
cannot name without expanding an entity, is read and refused rather than
skipped. Project entries are held to literal `*proj` paths that resolve to a
tracked file in the repository, so nothing expands into a name after it was
read and nothing is fetched from outside. In each:

- a `Version` or `VersionOverride` on any item, as an attribute or as
  metadata, in an `ItemGroup` or an `ItemDefinitionGroup`: a `PackageReference`,
  and any other item NuGet restores by its own version, such as a
  `DotNetCliToolReference`;
- `IsImplicitlyDefined` on any item, the mark the SDK puts on its own
  implicit references: NuGet leaves a reference so marked out of central
  management, and the build's judge below exempts one as the SDK's;
- a `PackageVersion`, `GlobalPackageReference` or `PackageDownload` item,
  each of which carries a version of its own, and any `Known*` item, whose
  metadata names the version of a pack restore downloads;
- a property whose name starts `ManagePackageVersionsCentrally`,
  `CentralPackage`, `Restore`, `NuGet`, `DirectoryPackagesProps` or
  `ImportDirectoryPackagesProps`: central management, a feed, a restore input,
  NuGet's own settings, or a second pin file. A prefix rather than a list, so
  a property NuGet adds later is refused before anyone has read it, and read
  after any leading underscores, since MSBuild's own inputs to these names
  (`_DirectoryPackagesPropsBasePath`) redirect them as surely;
- a property that imports a file by path (`CustomBefore*`, `CustomAfter*`,
  `DirectoryBuild*`, `ImportDirectoryBuild*`, `ImportProjectExtension*`,
  `MSBuildProjectExtensionsPath`, `MSBuildExtensionsPath`,
  `MSBuildUserExtensionsPath`, `ForceImport*`, `ImportByWildcard*`,
  `ImportUserLocations*`, `LanguageTargets`, `BeforeMicrosoftNET*`,
  `AfterMicrosoftNET*`), and any property named `*Targets` or `*Props`, the
  way the common targets name what they import (`CodeAnalysisTargets`); and
  `RuntimeFrameworkVersion` or any `*PackageVersion`, which pick a pack's
  version;
- any other property whose literal value is a drive, rooted or UNC path, or
  climbs past the top of the repository: whatever imports it, the gate never
  reads it;
- a `PackageReference` whose `Include` or `Update` holds an item transform
  (`@(…)`, `%(…)`), which copies another item's metadata, `Version` with it,
  or a property (`$(…)`), which expands first and may hold one; and any
  property holding an item reference, the same transform one step removed;
- an `Import` or an `Sdk` element, and a `<Project Sdk>` outside the named
  list of SDKs the .NET SDK bundles: each brings in MSBuild the gate never
  reads, and an unbundled SDK, some of which share the `Microsoft.NET.Sdk`
  prefix, is itself a NuGet package with a version;
- a `ProjectReference` naming anything but a literal path to a tracked
  `*proj` file: a `$(…)`, `@(…)` or `%(…)` or a wildcard can expand into
  another name, or several, after the gate has read it, and a drive, rooted,
  UNC or climbing path reaches MSBuild outside the repository, a share over
  the network; and one carrying `Properties`, `AdditionalProperties` or a
  `Set*` metadata, which hands the referenced project global properties that
  outrank its own and the pin file's, as a response file's do;
- a `Target` or a `UsingTask`: code, which runs during restore as readily as
  during a build, and inside which a `CreateProperty`, an
  `<Output PropertyName>` or an `<MSBuild Properties>` sets what no rule here
  can see. No project carries one; one that needs it is a change to the gate;
- a file that does not parse or is not text, or carries a `DOCTYPE`: one the
  gate cannot read is not one it has passed.

The pin file is read by the same rules, save for the `PackageVersion` and
`GlobalPackageReference` items and the central-management properties it
exists to hold. It must also set `ManagePackageVersionsCentrally` to `true`
and `CentralPackageVersionOverrideEnabled` to `false`, each once, in a
property group directly under `<Project>` and under no `Condition`, so the
value read is the one MSBuild evaluates. The second makes
the SDK refuse a plain override too; it is not enough alone, because a
project file's own properties are evaluated after it and can set it back,
which the first list refuses.

Beside them, the restore inputs no project names: any tracked `.rsp` (an
`MSBuild.rsp` or `Directory.Build.rsp` hands MSBuild global properties,
which outrank the pin file) but a root `Directory.Build.rsp` of printable
ASCII and tabs holding only blank lines and lines opening `#` in their first
column, which hands MSBuild nothing and stops its walk upward at the checkout
(#795), a `Directory.Packages.props` below the root
(NuGet takes the nearest above a project, so it would be the pin file for its
subtree), a `nuget.config` or a `global.json` anywhere but the root (each is
the nearest for its subtree too), a root `global.json` carrying
`msbuild-sdks`, a solution other than
`BlueprintAdmin.slnx`, a project entry in that one naming anything but a
literal path to a tracked `*proj`, and a NuGet lock file anywhere
(`packages.lock.json`, or the per-project `packages.<name>.lock.json` NuGet
reads before it): restore takes transitive versions from one beside a
project whose direct dependencies it matches, even with
`RestorePackagesWithLockFile` unset, and the build's judge compares only the
names the pin file lists (#747). Its path moves only by a `NuGet*` property,
which the first list refuses; npm's `package-lock.json` is none of NuGet's.

## What the build's judge refuses

`judge_build.py` closes what a static read cannot: a property value built
from other properties (`$(SomeRoot)\..\x`), handed to a property the common
targets import by a name none of the rules above catches (#562), and the
condition that chooses it, which may key on anything the build sets (#566).
It judges the build itself, not an evaluation standing in for it: each CI
build writes a binary log (`-bl`), and the judge replays it through MSBuild's
diagnostic file logger and reads every `Importing project "…" into project
"…"` line. Restore's evaluations write them as the build's do, under the
build's own global properties, environment and restore state, so no
condition can tell the judge from the build. In each log it refuses:

- an import outside the repository, the .NET install that replays the log,
  and the folder of a package one of the log's restores resolved
  (`<packages or fallback folder>/<id>/<version>/`, for a package its
  `project.assets.json` lists): a package the machine's cache holds from
  another build, or at another version, is none of the pin file's. A line
  naming an import in a shape the judge cannot read, a path holding a quote
  among them, is refused rather than skipped;
- a tracked project the log never evaluated, or holds no restore of: what
  the build did not run, nothing judged;
- in each project's `project.assets.json`, found beside the `nuget.g.props`
  or `nuget.g.targets` the log has it import, and never one the repository
  tracks:
  - central management off or overridable
    (`centralPackageVersionsManagementEnabled`,
    `centralPackageVersionOverrideDisabled`);
  - a nearest NuGet config other than the root `nuget.config`, or any
    other inside the repository;
  - a source the root `nuget.config` does not leave standing, save a local
    one inside the .NET install (a Windows runner's `library-packs`);
  - a packages or fallback folder inside the repository: restore takes a
    package already extracted there as it finds it, so it would be package
    content the repository chose;
  - central versions other than the pin file's literal ones, a dependency
    that is not centrally managed (save the SDK's implicit references and a
    `GlobalPackageReference`), and a pinned package resolved at another
    version.

It fails rather than judges when a log is missing or does not replay, when
it names no import, when an assets file was written after its log, and
where no .NET SDK is on `PATH`; an SDK other than
the one on `PATH` builds from outside that install, which the first rule
refuses.

## What it does not judge

A build the judge is not handed. It sees `pin-gate.yml`'s and the `host`
job's builds (Debug and Release on both operating systems, the same pair in
each) and each earlier commit's Release build
in `commits`, and no other: `drift` builds one test project alone and
`smoke-shard` builds Debug on Linux, and neither log is judged, as neither job's
restore holds the merge (*How it runs*). So a condition keyed on a context no
judged build has, such as one project built alone rather than through the
solution, or a developer's environment, imports what no judged log
recorded; the review reads for it. Adding contexts one by one was rejected in #566: each closes one route
and any other build-time state reopens it. Nor a file evaluation reads
without importing it, through a property function, or what a target does:
the rules above refuse every target, and the review reads the rest.

The code the build compiles and the tests run: the residual
`docs/harness-boundaries.md` already accepts for `src/**`, which asks for a
review, not a parser. Nor the root `nuget.config`'s feeds, the SDK
`global.json` pins, each a class E change that the review reads; nor the pin
file's own versions, which a session may move, since no guard judges that
file's content (`docs/harness-boundaries.md`, *Dependency manifests*), so a
moved version is the review's to read. Nor a file a build generates rather
than tracks.

## How it runs

**`pin-gate.yml` is the enforcing run, and its judges are the base commit's
copies** (#886). It runs on `workflow_run`, as `ci.yml` starts on a pull
request, which takes the workflow from the default branch, so a pull request
that edits it, either judge or `ci.yml` is still judged by what `main` holds.
It stands where `pull_request_target` stood, which GitHub's default policy
blocks on a public repository, so the workflow never started (#967). On each
operating system it takes both judges out of the default branch's commit the
workflow came from, runs the static read on the head before any of the head's
code runs, then builds Debug and Release and judges each log before the next
build restores. A base carrying no judge fails rather than falling back to the
head's copy. A run that `ci.yml` started on any event but a pull request
judges nothing.

Its verdicts, `pin-gate (ubuntu-latest)` and `pin-gate (windows-latest)`, are
commit statuses on the head: pending when the run starts, then each leg's own
conclusion, where only a pass passes. A `workflow_run` workflow's own check
runs land on the default branch's commit, not the head, so the legs are named
`judge (…)` and a last job posts the statuses. The jobs API can hold no
conclusion yet for a leg that has just ended, so that job reads it again over
a bounded wait before it posts an error. The statuses hold the merge, since
`main`'s ruleset requires them (#962). It does not hold the restore: `ci.yml`'s
jobs restore in parallel, as they already build and run the pull request's own
code, which is the residual above.

`workflow_run` runs beside the default branch's token, whatever run it heard,
which the judging legs hold to reading the repository and the packages their
restore reads. Only the two jobs that post a status write, and they check out
and run nothing of the head. A head from a fork is refused before anything is
checked out, so the build that runs beside that token is a branch of this
repository, whose author holds more than it grants; no status is posted for a
fork's head, which may be a commit a branch here also holds, so its verdict
stays missing. That build runs in the default branch's cache scope, where its
code could write an entry `main`'s runs then restore, and so does the main red
guard's run of a merge ref. Both workflows set `cache-mode: read`, which gives
their jobs a token that saves no cache. The one cache kept here is the record
that `main` passed a harness leg (`docs/harness-boundaries.md`, *The harness
legs decision*), which `ci.yml` saves on a push to `main`: its `web` and
`smoke-shard` jobs install from the registry, and every `setup-node` turns its
automatic cache off. The suite holds every workflow to all of it.

What it does not hold, against intent. The static read runs before the
head's code, but the build's judge reads what the head's build wrote, so a
project written to rewrite its own job's files after it runs is not refused
here; it is a project-file diff, and the review reads it. A branch can also
add a workflow whose job posts a passing status or check under the same name,
the residual `docs/harness-boundaries.md` accepts for the gates' check names.
And a change that relaxes a judge is itself judged by the copy it relaxes,
so it lands before the tree that needs it.

`ci.yml` runs the gate twice more. In the `host` job before its build, on
the Linux leg alone since the tree is the same on both, and its judge of each
build on both legs: the **head's copies**, the proposal tested against its own
tree, which a pull request changing the gate needs to see. In the `commits`
job, on each commit before the head and before that commit is built, because
a later bisect restores each one on a developer's machine. There a commit is
held only to the refusals its branch's fork point does not already carry: one
the fork point carries is a rule the judging copy holds and the fork point's
tree predates, most often one `main` gained after the branch forked, which no
commit of the branch can satisfy (#563).

In `ci.yml` the build's judge runs in the same two places, after the build
rather than before it, since the log is what it reads: in the `host` job on
both legs, after each of a Debug and a Release build, before the next one
restores over the `project.assets.json` both share, and in the `commits` job
after each commit's build. It fails on an assets file written after the log it
is read with, which only another restore since could have written. There a
commit is held only to the judge's refusals its fork point's build does not
already carry, as to the static read's, which costs one more build: the
fork point's. The gate's job is the merge, not the run: the build it judges
has already run the pull request's code, the residual above.

In the `commits` job, an exit above 1 from either judge, or a 1 that names no
refusal (an uncaught exception's traceback goes to stderr), is the judge not
running, and stops the job there. At the fork point alone, a judge that does
not run (its SDK pin older than the head's, under `rollForward: disable`), or
a build that fails, forgives nothing: every commit is held to that judge's
every refusal, and the other judge's inherited refusals still count.

In the `commits` job the **base commit's copies** judge, as in `pin-gate.yml`,
but only against accident: `ci.yml` is a file the pull request can edit, and
per-commit judging is not repeated in the enforcing run, which builds the head
alone. A session can write `.github/**` here (`docs/harness-local.md`,
*Residuals*), so a judge the head supplies is no judge of the head. The
`harness` job runs the suite beside it; `docs/testing.md` has the live
invocation.
