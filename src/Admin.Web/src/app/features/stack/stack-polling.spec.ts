import { TestBed } from '@angular/core/testing';
import { NEVER, of } from 'rxjs';
import { HostClient } from '../../core/host/host-client';
import { SseClient } from '../../core/host/sse-client';
import { builtInWidgets } from '../../workspace/built-in-pages';
import { WIDGETS } from '../../workspace/widgets';
import { WorkspaceGrid } from '../../workspace/workspace-grid';

const stack = {
  backend: { reachable: true, error: null, services: [] },
  frontend: { job: null, installed: true, deviceJob: null },
  reachability: [],
  lease: null,
  loadRun: null,
  stressRun: null,
  stressOverride: [],
  upRecreatesObservability: false,
};

function fakeHost() {
  return {
    stack: vi.fn(() => of(stack)),
    telemetryHealth: vi.fn(() => of({ reachable: true, error: null, services: [] })),
    telemetryAlerts: vi.fn(() => of({ reachable: true, error: null, loaded: [], waiting: [] })),
    telemetryOutbox: vi.fn(() => of({ reachable: true, error: null, services: [] })),
    config: vi.fn(() => of(undefined)),
    doctor: vi.fn(() => of({ checks: [] })),
    frontendDeviceReads: vi.fn(() => of({ checks: [] })),
  };
}

// The widgets' modules, loaded before the clock is faked, so the grid's lazy import lands on a microtask, and as the
// file loads, so no hook's timeout runs while they do.
await Promise.all(WIDGETS.map((w) => w.component()));

function configure(host: ReturnType<typeof fakeHost>): void {
  vi.useFakeTimers();
  TestBed.configureTestingModule({
    providers: [
      { provide: HostClient, useValue: host },
      { provide: SseClient, useValue: { follow: () => NEVER } },
    ],
  });
}

async function showPage() {
  const page = TestBed.createComponent(WorkspaceGrid);
  page.componentRef.setInput('pageId', 'stack');
  page.componentRef.setInput('widgets', builtInWidgets('stack'));
  page.detectChanges();
  await vi.advanceTimersByTimeAsync(0);
  page.detectChanges();
  await vi.advanceTimersByTimeAsync(0);
  return page;
}

// The page shown once as the file loads: a first render is the slow one, most of all jsdom parsing the components'
// stylesheets, and no test's timeout runs here.
configure(fakeHost());
await showPage();
TestBed.resetTestingModule();
vi.useRealTimers();

// Issue #385: a page that is not showing polls nothing. Leaving a page destroys the page and the grid that holds its
// widgets, which is what this does to the built-in Stack page as the console ships it.
describe('the Stack page', () => {
  let host: ReturnType<typeof fakeHost>;

  beforeEach(() => {
    host = fakeHost();
    configure(host);
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it('polls the stack, the signals, the alerts and the outbox while it shows, and nothing once it is left', async () => {
    const page = await showPage();
    expect(page.nativeElement.querySelectorAll('.ws-body > *').length).toBe(11);

    const reads = () =>
      [host.stack, host.telemetryHealth, host.telemetryAlerts, host.telemetryOutbox].map(
        (read) => read.mock.calls.length,
      );
    // rxjs schedules the first tick of `timer(0, …)` as an interval, which the fake clock fires a millisecond in.
    await vi.advanceTimersByTimeAsync(1);
    const shown = reads();
    expect(shown).toEqual([1, 1, 1, 1]);

    // Past the ticks at 3, 6, 9, 12 and 15 s and short of the next, so no tick sits on the window's edge.
    await vi.advanceTimersByTimeAsync(16_500);
    // Six widgets read the stack and share one poll, a read each 3 s; the strips read each 15 s.
    const before = reads();
    expect(before).toEqual([shown[0] + 5, shown[1] + 1, shown[2] + 1, shown[3] + 1]);

    page.destroy();
    await vi.advanceTimersByTimeAsync(120_000);

    expect(reads()).toEqual(before);
  });
});
