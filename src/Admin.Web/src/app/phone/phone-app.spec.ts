import { ComponentFixture, TestBed } from '@angular/core/testing';
import { BehaviorSubject, NEVER, Observable, of, throwError } from 'rxjs';
import { HostClient } from '../core/host/host-client';
import { JobSummary } from '../core/host/host-types';
import { JobEvent, SseClient } from '../core/host/sse-client';
import { PHONE_VIEW } from '../core/phone/phone-view';
import { firstRender } from '../first-render-testing';
import { TabVisibility } from '../workspace/polled-feed';
import { PhoneApp } from './phone-app';
import { PhoneConnection } from './phone-connection';
import { JOBS_REFRESH_MS } from './phone-jobs';

const job = (id: string, startedAt: string, exitCode: number | null = null): JobSummary => ({
  id,
  commandLine: `docker compose ${id}`,
  state: exitCode === null ? 'Running' : 'Exited',
  exitCode,
  startedAt: `2026-12-28T10:${startedAt}:00Z`,
});

let jobs: JobSummary[];
let visible: BehaviorSubject<boolean>;
let closed: string[];
let host: Record<string, ReturnType<typeof vi.fn>>;
let follow: ReturnType<typeof vi.fn>;

/** Every read the phone is admitted to; a call of anything else fails, as the host would refuse it. */
function setUp(): void {
  jobs = [];
  closed = [];
  visible = new BehaviorSubject(true);
  host = {
    stack: vi.fn(() => NEVER),
    jobs: vi.fn(() => of(jobs)),
    brokerQueues: vi.fn(() => NEVER),
    platformMap: vi.fn(() => NEVER),
    telemetryHealth: vi.fn(() => NEVER),
    trace: vi.fn(() => throwError(() => new Error('network down'))),
    telemetryOutbox: vi.fn(() => NEVER),
    telemetryAlerts: vi.fn(() =>
      of({
        reachable: true,
        error: null,
        loaded: [
          {
            group: 'g',
            name: 'OutboxGrowth',
            state: 'firing',
            health: 'ok',
            severity: 'page',
            alerts: 1,
            summary: 'The outbox grows',
          },
        ],
        waiting: [],
      }),
    ),
  };
  follow = vi.fn((id: string) => new Observable<JobEvent>(() => () => closed.push(id)));
  TestBed.configureTestingModule({
    providers: [
      { provide: HostClient, useValue: host },
      { provide: SseClient, useValue: { follow } },
      { provide: TabVisibility, useValue: { visible$: visible } },
      { provide: PHONE_VIEW, useValue: true },
    ],
  });
}

function render(): ComponentFixture<PhoneApp> {
  const fixture = TestBed.createComponent(PhoneApp);
  fixture.detectChanges();
  return fixture;
}

async function settle(fixture: ComponentFixture<PhoneApp>, ms = 0): Promise<void> {
  await vi.advanceTimersByTimeAsync(ms);
  fixture.detectChanges();
  TestBed.tick();
}

const texts = (fixture: ComponentFixture<PhoneApp>, selector: string): string[] =>
  [...(fixture.nativeElement as HTMLElement).querySelectorAll(selector)].map((e) =>
    (e.textContent ?? '').replace(/\s+/g, ' ').trim(),
  );

await firstRender(() => {
  setUp();
  render();
});

describe('PhoneApp', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    setUp();
  });

  afterEach(() => {
    TestBed.resetTestingModule();
    vi.useRealTimers();
  });

  it('shows its sections in the set order, and says once that it is a view', async () => {
    const fixture = render();
    await settle(fixture);

    expect(texts(fixture, '.tile > h2')).toEqual([
      'Stack',
      'Alerts',
      'Running jobs',
      'Golden signals',
      'Outbox',
      'Queues and dead letters',
      'Trace',
      'Platform map',
    ]);
    expect(texts(fixture, '.view-only')).toHaveLength(1);
  });

  it('says that the stack on screen may be out of date once a read of it fails', async () => {
    host['stack'].mockReturnValueOnce(
      of({
        backend: { reachable: true, error: null, services: [] },
        reachability: [{ name: 'Gateway', url: 'http://localhost:5000', up: true, status: 200, published: true }],
      }),
    );
    host['stack'].mockReturnValue(throwError(() => new Error('network down')));
    const fixture = render();
    await settle(fixture);
    const stale = '#phone-stack + .error';
    expect(texts(fixture, stale)).toEqual([]);

    await settle(fixture, 3000);

    expect(texts(fixture, stale)).toEqual(['The stack was not read again, so this may be out of date: network down']);
    expect(texts(fixture, '.reachability')).toEqual(['Gateway up 200']);
  });

  it('says once that there is no connection and since when what it shows stands, until there is an answer', async () => {
    vi.setSystemTime(new Date(2026, 11, 29, 10, 42, 7));
    host['stack'].mockReturnValueOnce(
      of({ backend: { reachable: true, error: null, services: [] }, reachability: [] }),
    );
    host['stack'].mockReturnValue(throwError(() => new Error('network down')));
    const connection = TestBed.inject(PhoneConnection);
    connection.answered();
    const fixture = render();
    await settle(fixture, 3000);
    expect(texts(fixture, '.offline')).toEqual([]);

    connection.unanswered(Date.now());
    await settle(fixture);

    expect(texts(fixture, '.offline')).toEqual([
      'There is no connection to the console. What is shown stands as of Dec 29, 2026, 10:42:07 AM or earlier, ' +
        'and is read again once the connection is back.',
    ]);
    expect(texts(fixture, '#phone-stack + .error')).toEqual([]);

    connection.answered();
    await settle(fixture);
    expect(texts(fixture, '.offline')).toEqual([]);
  });

  it('says that nothing has been read yet when no answer ever came', async () => {
    const fixture = render();
    TestBed.inject(PhoneConnection).unanswered(Date.now());
    await settle(fixture);

    expect(texts(fixture, '.offline')).toEqual([
      'There is no connection to the console, and nothing has been read yet. It is tried again by itself.',
    ]);
  });

  it('asks for the trace on screen again once the connection is back, and for none that was only typed', async () => {
    const fixture = render();
    await settle(fixture);
    const connection = TestBed.inject(PhoneConnection);
    const input = (fixture.nativeElement as HTMLElement).querySelector<HTMLInputElement>('app-trace-widget input')!;
    const loseAndRecover = async (): Promise<void> => {
      connection.unanswered(Date.now());
      await settle(fixture);
      connection.answered();
      await settle(fixture);
    };
    const type = (id: string): void => {
      input.value = id;
      input.dispatchEvent(new Event('input'));
    };
    type('corr-1');
    await loseAndRecover();
    expect(host['trace']).not.toHaveBeenCalled();

    input.form!.dispatchEvent(new Event('submit'));
    await settle(fixture);
    type('corr-2');
    await loseAndRecover();

    const asked = (): string[] => host['trace'].mock.calls.map(([id]) => id as string);
    expect(asked()).toEqual(['corr-1', 'corr-1']);

    // Reload reads a typed id when no timeline is on screen, and that one is then the last asked for.
    const buttons = (fixture.nativeElement as HTMLElement).querySelectorAll<HTMLButtonElement>(
      'app-trace-widget button',
    );
    [...buttons].find((b) => b.textContent?.trim() === 'Reload')!.click();
    await settle(fixture);
    await loseAndRecover();
    expect(asked().slice(2)).toEqual(['corr-2', 'corr-2']);
  });

  it('reads an opened map again by itself', async () => {
    host['platformMap'].mockReturnValue(throwError(() => new Error('network down')));
    const fixture = render();
    const map = (fixture.nativeElement as HTMLElement).querySelector<HTMLDetailsElement>('#phone-map + details')!;
    map.open = true;
    map.dispatchEvent(new Event('toggle'));
    await settle(fixture);
    const reads = host['platformMap'].mock.calls.length;

    await settle(fixture, 5000);

    expect(host['platformMap'].mock.calls.length).toBeGreaterThan(reads);
  });

  it('reads the map only once it is opened', async () => {
    const fixture = render();
    await settle(fixture);
    expect(host['platformMap']).not.toHaveBeenCalled();

    const map = (fixture.nativeElement as HTMLElement).querySelector<HTMLDetailsElement>('#phone-map + details')!;
    map.open = true;
    map.dispatchEvent(new Event('toggle'));
    await settle(fixture);

    expect(host['platformMap']).toHaveBeenCalledTimes(1);
  });

  it('says what a firing rule means, which the desktop shows on hover', async () => {
    const fixture = render();
    await settle(fixture);

    expect(texts(fixture, '.rule-summary')).toEqual(['The outbox grows']);
  });

  it('says that no job is running, and opens no stream', async () => {
    jobs = [job('up', '01', 0)];
    const fixture = render();
    await settle(fixture);

    expect(texts(fixture, 'app-phone-jobs')).toEqual(['No job is running.']);
    expect(follow).not.toHaveBeenCalled();
  });

  it('follows the newest running job alone, and another when it is chosen', async () => {
    jobs = [job('up', '01', 0), job('logs', '02'), job('pull', '03')];
    const fixture = render();
    await settle(fixture);

    expect(texts(fixture, '.jobs button')).toEqual(['docker compose pull running', 'docker compose logs running']);
    expect(follow.mock.calls).toEqual([['pull']]);

    (fixture.nativeElement as HTMLElement).querySelectorAll<HTMLButtonElement>('.jobs button')[1].click();
    await settle(fixture);

    expect(closed).toEqual(['pull']);
    expect(follow.mock.calls).toEqual([['pull'], ['logs']]);
  });

  it('keeps the followed job listed with its exit code once it ends', async () => {
    jobs = [job('up', '01')];
    const fixture = render();
    await settle(fixture);

    jobs = [job('up', '01', 1), job('logs', '02')];
    await settle(fixture, JOBS_REFRESH_MS);

    expect(texts(fixture, '.jobs button')).toEqual(['docker compose logs running', 'docker compose up exited 1']);
    expect(follow.mock.calls).toEqual([['up']]);
  });

  it('reads nothing and holds no stream while the page is hidden, and starts again when it shows', async () => {
    jobs = [job('up', '01')];
    const fixture = render();
    await settle(fixture);

    visible.next(false);
    await settle(fixture);
    const reads = Object.values(host).map((read) => read.mock.calls.length);
    await settle(fixture, 60_000);

    expect(closed).toEqual(['up']);
    expect(Object.values(host).map((read) => read.mock.calls.length)).toEqual(reads);

    visible.next(true);
    await settle(fixture);

    expect(host['jobs'].mock.calls.length).toBe(2);
    expect(follow.mock.calls).toEqual([['up'], ['up']]);
  });
});
