import { OutputLine } from '../../core/host/host-types';

export type StepState = 'pending' | 'running' | 'done' | 'failed' | 'skipped';

export interface StepRow {
  name: string;
  state: StepState;
  /** From the step's marker line to the next one, or to the job's last line; null while it runs or never ran. */
  seconds: number | null;
  /** The line the job wrote when it stopped here, for a failed step. */
  detail: string | null;
}

interface Step {
  name: string;
  state: StepState;
  startedAt: number;
  endedAt: number;
  detail: string | null;
}

/**
 * What a job writes on Stderr when a step fails: `the load run stops here.`, `… exited with 1; the reset stops here.`,
 * `k6 exited 99: …`, and the projection rebuild's `<command line> exited with 1.`, after which that job goes on.
 */
const STOPS = /\bstops here\.?$|\bexited (?:with )?-?\d+\b/;

/** The load run's and the stress run's verdict on k6. The stress run writes it after its summary has started. */
const K6_EXITED = /^k6 exited (-?\d+):/;
/** Owner: `StressRunService.Verdicts` in the host: the knee was found and the run stopped there, which is its aim. */
const KNEE_STOP = 108;

/**
 * The steps of a job that runs several under one (`ProcessSpec.Steps`): the load run, the stress run, Reset and the
 * projection rebuild. The host names the steps before the first line; each starts at the marker line the job writes,
 * `== name` or a `$ command line` that contains the name, and a step the job never reaches stays pending until the
 * job ends. A step's failure line ends it failed there, because the projection rebuild starts the BFF again after a
 * failed replay. Nothing is read that the job does not print.
 */
export class StepTracker {
  private readonly steps: Step[];
  private current = -1;
  private lastAt = NaN;
  /** The job's exit code is the stress run's knee stop, which is no step's failure. */
  private stoppedAtKnee = false;

  constructor(names: readonly string[]) {
    this.steps = names.map((name) => ({ name, state: 'pending', startedAt: NaN, endedAt: NaN, detail: null }));
  }

  /** Whether these are the steps this tracker was made for. */
  is(names: readonly string[]): boolean {
    return names.length === this.steps.length && names.every((name, i) => name === this.steps[i].name);
  }

  add(line: OutputLine): void {
    const at = Date.parse(line.at);
    if (!Number.isNaN(at)) this.lastAt = at;

    const next = this.marked(line.text);
    if (next > this.current) {
      this.end('done', at);
      this.current = next;
      this.steps[next].state = 'running';
      this.steps[next].startedAt = at;
    } else if (this.k6Ended(line)) {
      return;
    } else if (this.current >= 0 && line.stream === 'Stderr' && STOPS.test(line.text)) {
      this.steps[this.current].detail = line.text;
      this.end('failed', at);
    }
  }

  /**
   * Reads k6's verdict, which is the `run` step's though a later one has started. A knee stop fails no step; any other
   * verdict on a `run` still current is left to end it as every step's stop line does.
   */
  private k6Ended(line: OutputLine): boolean {
    const verdict = line.stream === 'Stderr' ? K6_EXITED.exec(line.text) : null;
    const run = this.steps.findIndex((s) => s.name === 'run');
    if (!verdict || run < 0) return false;
    if (Number(verdict[1]) === KNEE_STOP) {
      this.stoppedAtKnee = true;
      return true;
    }
    if (run >= this.current) return false;
    this.steps[run].state = 'failed';
    this.steps[run].detail = line.text;
    return true;
  }

  /**
   * The job ended: the step it was in ends with it, and the steps it never reached are skipped. That step failed when
   * the job did, unless an earlier step failed or was passed over, which is then why the job exited non-zero.
   */
  finish(exitCode: number): void {
    const earlier = this.steps.slice(0, Math.max(this.current, 0));
    const explained = earlier.some((s) => s.state === 'failed' || s.state === 'pending');
    this.end(exitCode === 0 || explained || this.stoppedAtKnee ? 'done' : 'failed', this.lastAt);
    for (const step of this.steps) if (step.state === 'pending') step.state = 'skipped';
  }

  snapshot(): StepRow[] {
    return this.steps.map((s) => {
      const seconds = Math.round((s.endedAt - s.startedAt) / 1000);
      return {
        name: s.name,
        state: s.state,
        seconds:
          s.state === 'done' || s.state === 'failed' ? (Number.isNaN(seconds) ? null : Math.max(0, seconds)) : null,
        detail: s.detail,
      };
    });
  }

  /** The step a marker line starts, or -1; a step not yet started is the only one it can be. */
  private marked(text: string): number {
    const from = this.current + 1;
    if (text.startsWith('== ')) {
      const name = text.slice(3).split(/[ :]/, 1)[0];
      const index = this.steps.findIndex((s, i) => i >= from && s.name === name);
      return index;
    }
    if (text.startsWith('$ ')) return this.steps.findIndex((s, i) => i >= from && text.includes(s.name));
    return -1;
  }

  private end(state: 'done' | 'failed', at: number): void {
    const step = this.steps[this.current];
    if (step?.state !== 'running') return;
    step.state = state;
    step.endedAt = at;
  }
}
