import { Injectable, signal } from '@angular/core';

/**
 * How long a palette request lives, counted from the key press. The palette navigates to the Scenario page as it asks,
 * so the wait covers the widget's lazy load and then the catalog's, the users' and the runbooks'. It lapses here
 * whatever is still loading, so no run starts long after anybody asked for one, nor on a Scenario widget created later.
 * A widget drops it sooner once all has loaded and Run is still blocked, and when it goes.
 */
export const LAUNCH_WINDOW_MS = 10_000;

/**
 * A run asked for from outside the Scenario screen, by the command palette. It is held here rather than in the URL,
 * so a link, a bookmark or a reload never publishes and orders: only a deliberate command does.
 */
@Injectable({ providedIn: 'root' })
export class ScenarioLauncher {
  private readonly requested = signal(false);
  private lapse: ReturnType<typeof setTimeout> | null = null;

  readonly pending = this.requested.asReadonly();

  request(): void {
    this.requested.set(true);
    if (this.lapse !== null) clearTimeout(this.lapse);
    this.lapse = setTimeout(() => this.take(), LAUNCH_WINDOW_MS);
  }

  /** Clears the request and says whether there was one, so exactly one screen acts on it. */
  take(): boolean {
    const was = this.requested();
    this.requested.set(false);
    if (this.lapse !== null) {
      clearTimeout(this.lapse);
      this.lapse = null;
    }
    return was;
  }
}
