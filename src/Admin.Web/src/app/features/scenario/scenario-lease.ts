import { signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { LeaseChange } from '../../core/host/host-types';
import { ScenarioCalls, describe } from './scenario-calls';
import { Script } from './scenario-run';

/** The change to the stack a script holds for its cause (spec §5.3): taken, added to, and always restored. */
export class ScenarioLease {
  /** Whether the `lease` step took a lease this run has still to end. */
  private taken = false;

  /** The changes the host may make for a script, by id, for the note before Run: the host's table, not a copy of it. */
  readonly changes = signal<LeaseChange[]>([]);

  constructor(private readonly calls: ScenarioCalls) {}

  /** A new run: no lease taken. */
  begin(): void {
    this.taken = false;
  }

  /**
   * What Run will change in the stack and for how long, said before it is pressed (spec §5.3): the host's own titles for the
   * script's changes, and the hold the host restores itself at. Empty for a script that changes nothing.
   */
  note(script: Script): string {
    const lease = script.lease;
    if (!lease) return '';
    const table = this.changes();
    const named = lease.changes.map((id) => table.find((c) => c.id === id)?.title ?? id);
    const services = [...new Set(lease.changes.map((id) => table.find((c) => c.id === id)?.service ?? id))];
    return $localize`Run changes the stack: ${named.join(', then ')}:changes: (${services.join(', ')}:services:). Everything is restored when the run ends, is cancelled or fails, and the host restores it by itself after ${Math.round(lease.holdSeconds / 60)}:minutes: minutes at most.`;
  }

  /**
   * Takes the script's lease (spec §5.3): the host makes its changes in order, waits for each service to be healthy, and
   * answers the lease held, which takes a minute or two for a recreated service. A refusal (another run holds the stack, or a
   * change failed and was undone) is the step's failure, said as the host said it.
   */
  async take(script: Script): Promise<boolean> {
    const lease = script.lease;
    if (!lease || this.calls.cancelled) return false;

    this.calls.patch('lease', {
      state: 'running',
      detail: $localize`Asking the host to change the stack and waiting for each service to be healthy, up to 3 minutes a change. ${this.note(script)}:note:`,
    });

    try {
      const held = await firstValueFrom(
        this.calls.host.leaseAcquire({
          changes: [...lease.changes],
          holdSeconds: lease.holdSeconds,
          label: script.title,
        }),
      );
      this.taken = true;
      this.calls.patch('lease', {
        state: 'ok',
        detail: $localize`Held: ${held.title}:title:. The host restores it by itself at ${held.expiresAt}:expiresAt:.`,
      });
      return !this.calls.cancelled;
    } catch (e: unknown) {
      // A 500 is a change that failed: the host undid it, or says it could not and keeps the lease. Only that answer can leave
      // a lease of this run's behind, so only it sends the run to the restore; a 400 or a 409 changed nothing, and a 409's lease
      // is another run's, which this one must not restore.
      if ((e as { status?: number } | null)?.status === 500) this.taken = true;
      if (this.calls.cancelled) return false;
      this.calls.patch('lease', { state: 'failed', detail: describe(e) });
      return false;
    }
  }

  /**
   * Adds to the lease already held the change the script's cause needs only now (spec §5.3). A refusal is the step's
   * failure, said as the host said it. A 500 is a change that failed, undone or not: the lease is already the run's to
   * restore, so nothing is set that the lease step did not set.
   */
  async takeLateChange(script: Script): Promise<boolean> {
    const change = script.lateChange;
    if (!change || this.calls.cancelled) return false;

    this.calls.patch('stop', {
      state: 'running',
      detail: $localize`Asking the host to add ${change}:change: to the lease and waiting for it to be made. ${this.note(script)}:note:`,
    });

    try {
      const held = await firstValueFrom(this.calls.host.leaseAddChange(change));
      this.calls.patch('stop', {
        state: 'ok',
        detail: $localize`Held: ${held.title}:title:. The host restores it by itself at ${held.expiresAt}:expiresAt:.`,
      });
      return !this.calls.cancelled;
    } catch (e: unknown) {
      // A 409 says no lease is held: the deadline already restored it, and a lease taken since is another run's, which the restore
      // step must not end. A 500 is a change the host undid, or says it could not and keeps the lease, so the restore still runs.
      if ((e as { status?: number } | null)?.status === 409) this.taken = false;
      if (this.calls.cancelled) return false;
      this.calls.patch('stop', { state: 'failed', detail: describe(e) });
      return false;
    }
  }

  /**
   * Ends the lease the run took, if it took one. It does not wait for the steps before it to have succeeded and is not
   * stopped by Cancel; a restore that fails is said plainly, because the lease is then still held and the
   * host retries it, and the Stack screen shows it with Restore now.
   */
  async restore(script: Script): Promise<void> {
    if (!script.steps.includes('restore')) return;

    if (!this.taken) {
      this.calls.patch('restore', { state: 'skipped', detail: $localize`No lease was taken, so nothing was changed.` });
      return;
    }

    this.calls.patch('restore', {
      state: 'running',
      detail: $localize`Asking the host to restore the stack and waiting for each service to be running.`,
    });

    try {
      await firstValueFrom(this.calls.host.leaseRestore());
      this.taken = false;
      this.calls.patch('restore', { state: 'ok', detail: $localize`The stack is as the run found it.` });
    } catch (e: unknown) {
      this.calls.patch('restore', {
        state: 'failed',
        detail: $localize`The restore failed: ${describe(e)}:error: The lease is still held; the host tries again every 30 seconds, and the Stack screen has Restore now.`,
      });
    }
  }
}
