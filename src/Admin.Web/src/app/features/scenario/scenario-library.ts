import { computed, signal } from '@angular/core';
import { HostClient } from '../../core/host/host-client';
import { ApiCatalogView, ManifestView, RunbookCatalogue } from '../../core/host/host-types';
import { StepView, describe, initialSteps } from './scenario-calls';
import {
  LibraryEntry,
  RunnableScenario,
  causesOf,
  libraryEntries,
  resolveScenario,
  runnableScenario,
  scenarioSteps,
} from './scenario-manifest';
import { SCRIPTS, SCRIPT_KEYS, Script, ScriptKey, resolveOperations } from './scenario-run';

/**
 * The Scenario screen's library (adopter manifest design §6.2): the platform's scripts in `SCRIPT_KEYS`'s order, then the
 * manifest's scenarios, each marked with the manifest's name and a refused one with its failures; the one chosen; and
 * what a chosen scenario is resolved against before Run, its causes' confirmations among them.
 */
export class ScenarioLibrary {
  /** The adopter's manifest as the host read it; null with no answer. */
  readonly manifest = signal<ManifestView | null>(null);
  /** The game day's runbooks, which a scenario's causes and restores are resolved against (§5.8); null until read. */
  readonly runbooks = signal<RunbookCatalogue | null>(null);
  /**
   * What each cause's confirmation was answered with on this page, by step id (§6.2). Never kept past the choice or the
   * run, as the Runbooks screen keeps none.
   */
  readonly confirmations = signal<Record<string, string>>({});
  /** The chosen entry's key: a `ScriptKey`, or a manifest scenario's `<manifest>/<name>`. */
  readonly script = signal<string>('deliver');

  readonly entries = computed<LibraryEntry[]>(() => [
    ...SCRIPT_KEYS.map((key) => ({ key, title: SCRIPTS[key].title, manifest: null, errors: [] })),
    ...libraryEntries(this.manifest()?.name ?? null, this.manifest()?.scenarios ?? []),
  ]);

  /** The chosen manifest scenario, where the choice is one the host's checks passed; null for a platform script. */
  readonly scenario = computed<RunnableScenario | null>(() => {
    const m = this.manifest();
    return runnableScenario(this.script(), m?.name ?? null, m?.owner ?? null, m?.scenarios ?? []);
  });

  /** The platform script chosen, or null where the choice is a manifest scenario. */
  readonly platformScript = computed<Script | null>(() => scriptOf(this.script()));

  /** The causes Run will make, each with the confirmation its phase takes, named before Run as a lease's changes are. */
  readonly causes = computed(() => {
    const scenario = this.scenario();
    return scenario ? causesOf(scenario, this.runbooks()) : [];
  });

  /** Whether every cause that takes a confirmation has been given the one its phase names. */
  readonly confirmed = computed(() =>
    this.causes().every((c) => c.confirmWith === null || this.confirmations()[c.step] === c.confirmWith),
  );

  constructor(private readonly host: HostClient) {}

  /** The manifest the host read; a manifest with scenarios has the game day's catalogue read for them. */
  setManifest(view: ManifestView | null): void {
    this.manifest.set(view);
    if ((view?.scenarios.length ?? 0) > 0) this.loadRunbooks();
  }

  /** The game day's catalogue, read for a manifest's scenarios alone: a platform script names no runbook. */
  loadRunbooks(): void {
    this.host.runbooks().subscribe({
      next: (catalogue) => this.runbooks.set(catalogue),
      error: (e: unknown) => this.runbooks.set({ runbooks: [], error: describe(e) }),
    });
  }

  /** What the choice needs from the catalog and the realm users, or the reasons it cannot start. */
  resolve(view: ApiCatalogView, users: readonly string[]): { operations: object | null; missing: string[] } {
    const scenario = this.scenario();
    if (scenario) return resolveScenario(scenario, view, users, this.runbooks());
    const script = this.platformScript();
    if (script) return resolveOperations(view, script);
    // A refused scenario, or one gone since it was chosen: it cannot be run, and the library says why.
    const entry = this.entries().find((e) => e.key === this.script());
    return { operations: null, missing: entry?.errors ?? [$localize`No such script.`] };
  }

  /** The library's line for a key: a manifest scenario's title marked with its manifest's name. */
  titleOf(key: string): string {
    return this.entries().find((e) => e.key === key)?.title ?? key;
  }

  /** The step rows a choice shows before it runs: a refused scenario has none. */
  stepsOf(key: string): StepView[] {
    const scenario = this.scenario();
    if (scenario?.key === key) return scenarioSteps(scenario);
    return scriptOf(key) ? initialSteps(key as ScriptKey) : [];
  }
}

/** The platform script a key names, or null for any other key. */
export function scriptOf(key: string): Script | null {
  return Object.prototype.hasOwnProperty.call(SCRIPTS, key) ? SCRIPTS[key as ScriptKey] : null;
}
