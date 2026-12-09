import { Observable, of, throwError } from 'rxjs';
import { HostClient } from '../../core/host/host-client';
import {
  ApiCatalogView,
  ApiOperation,
  JobView,
  ManifestProcess,
  ProxyRequest,
  ProxyResult,
  ScenarioStepSpec,
} from '../../core/host/host-types';
import { DRAIN_POLL_MS } from '../api/api-client';
import { ScenarioCalls } from './scenario-calls';
import { RunnableScenario, scenarioSteps } from './scenario-manifest';
import { JOB_POLL_MS, ManifestScenarioRun } from './scenario-manifest-run';
import { ScenarioWaits } from './scenario-waits';

// A manifest scenario's steps taken by the runner (adopter manifest design §4.7, §6.2, §11), against a stub of the host.

const orderId = '0199a1b2-0000-7000-8000-000000000002';
const productId = '0199a1b2-0000-7000-8000-000000000001';

function operation(id: string, members: Partial<ApiOperation> = {}): ApiOperation {
  const [source, name] = id.split(':');
  return {
    id,
    source,
    name,
    method: 'POST',
    url: `http://localhost:5100/${name}`,
    pathParameters: [],
    queryParameters: [],
    exampleBody: null,
    hasCommandId: false,
    edgePolicy: 'authenticated',
    available: true,
    ...members,
  };
}

const publish = operation('catalog:PublishProduct', {
  exampleBody: '{"commandId":"x","name":"Mug"}',
  hasCommandId: true,
});
const place = operation('ordering:PlaceOrder', {
  exampleBody: '{"commandId":"x","items":[{"productId":"p","quantity":1}]}',
  hasCommandId: true,
});
const award = operation('loyalty:GetAward', {
  method: 'GET',
  url: 'http://localhost:5000/api/v1/loyalty/orders/{id}/points',
  pathParameters: [{ name: 'id', required: true, type: 'string' }],
});

const catalog: ApiCatalogView = {
  operations: [publish, place, award],
  sources: [],
} as unknown as ApiCatalogView;

function scenario(steps: ScenarioStepSpec[]): RunnableScenario {
  return {
    key: 'acme-shop/points',
    manifest: 'acme-shop',
    name: 'points',
    title: 'Points',
    intro: 'Points.',
    owner: 'acme/shop-stack',
    steps,
  };
}

const awardProcess: ManifestProcess = {
  name: 'points-award',
  service: 'loyalty',
  url: 'http://localhost:5000/api/v1/loyalty/orders/{id}/award',
  key: 'order',
  owner: 'acme',
};

/** A host that answers the proxy from `answer`, the token clock with nothing held, and the game day's jobs. */
/**
 * A host that answers the proxy from `answer`, the token clock, and the game day's jobs: the cause's job `j1` reads
 * Running for `causeRuns` reads, and while it does the host refuses a restore 409, as `ComposeGate` does; the restore's
 * job `j2` exits `restoreExit`, and any job `exit` otherwise.
 */
function stubHost(
  answer: (request: ProxyRequest) => ProxyResult,
  jobs: { cause?: boolean; exit?: number; causeRuns?: number; restoreExit?: number } = {},
) {
  const sent: ProxyRequest[] = [];
  const posted: string[] = [];
  let causeReads = 0;
  const causeRunning = () => causeReads < (jobs.causeRuns ?? 0);
  const host = {
    proxy: (request: ProxyRequest): Observable<ProxyResult> => {
      sent.push(request);
      return of(answer(request));
    },
    tokenClock: () => of({ held: true, renewsAt: null }),
    runbookCause: (name: string, phase: string | null, confirm: string | null) => {
      posted.push(`cause ${name} ${phase} ${confirm}`);
      return jobs.cause === false
        ? throwError(() => ({ error: { detail: 'Causing OutboxGrowth costs the stack.' } }))
        : of({
            id: 'j1',
            commandLine: 'game_day.py outbox-growth --cause',
            state: 'Running',
            exitCode: null,
            startedAt: '',
          });
    },
    runbookRestore: (name: string) => {
      if (causeRunning()) {
        posted.push(`refused restore ${name}`);
        return throwError(() => ({ status: 409, error: { detail: 'A game day cause is still running.' } }));
      }
      posted.push(`restore ${name}`);
      return of({
        id: 'j2',
        commandLine: 'game_day.py outbox-growth --restore',
        state: 'Running',
        exitCode: null,
        startedAt: '',
      });
    },
    job: (id: string): Observable<JobView> => {
      if (id === 'j1') causeReads += 1;
      const running = id === 'j1' && causeReads <= (jobs.causeRuns ?? 0);
      const exit = id === 'j2' && jobs.restoreExit !== undefined ? jobs.restoreExit : (jobs.exit ?? 0);
      return of({
        summary: {
          id,
          commandLine: '',
          state: running ? 'Running' : 'Exited',
          exitCode: running ? null : exit,
          startedAt: '',
        },
        lines: [],
      } as JobView);
    },
  };
  return { host: host as unknown as HostClient, sent, posted };
}

function responded(status: number, body: unknown): ProxyResult {
  return { outcome: 'responded', status, body: JSON.stringify(body), headers: {}, bodyTruncated: false } as ProxyResult;
}

function runner(host: HostClient, processes: ManifestProcess[] = []) {
  const calls = new ScenarioCalls(host);
  const waits = new ScenarioWaits(calls);
  waits.processes = processes;
  const run = new ManifestScenarioRun(calls, waits, () => 'fresh-command');
  return { calls, waits, run };
}

function start(r: ReturnType<typeof runner>, chosen: RunnableScenario, confirmations: Record<string, string> = {}) {
  r.calls.steps.set(scenarioSteps(chosen));
  r.calls.begin();
  const operations = Object.fromEntries(catalog.operations.map((o) => [o.id, o]));
  return r.run.run({
    scenario: chosen,
    operations,
    run: 'r1',
    identity: { username: 'admin', password: null },
    confirmations,
    catalog,
  });
}

const stateOf = (r: ReturnType<typeof runner>) => r.calls.steps().map((s) => `${s.key}:${s.state}`);

describe('ManifestScenarioRun', () => {
  afterEach(() => vi.useRealTimers());

  it('fills a from with an earlier answer, sets the body, sends as the step says and under the step id', async () => {
    const { host, sent } = stubHost((request) =>
      request.url.endsWith('PublishProduct') ? responded(201, productId) : responded(201, orderId),
    );
    const r = runner(host);

    await start(
      r,
      scenario([
        { id: 'publish', kind: 'call', operation: 'catalog:PublishProduct', as: 'demo', save: { product: '' } },
        {
          id: 'place',
          kind: 'call',
          operation: 'ordering:PlaceOrder',
          set: [
            { field: 'items.0.productId', from: 'product' },
            { field: 'items.0.quantity', value: 2 },
          ],
          save: { order: '' },
        },
      ]),
    );

    expect(stateOf(r)).toEqual(['publish:ok', 'place:ok']);
    expect(sent.map((s) => [s.identity?.username, s.correlationId])).toEqual([
      ['demo', 'scenario-r1-publish'],
      ['admin', 'scenario-r1-place'],
    ]);
    expect(JSON.parse(sent[1].body ?? '')).toEqual({
      commandId: 'fresh-command',
      items: [{ productId, quantity: 2 }],
    });
    expect(r.calls.steps()[1].detail).toBe(`Answered 201; saved order = ${orderId}.`);
  });

  it('fails a call whose answer misses its expect, and one with nothing to save at its path', async () => {
    const { host } = stubHost(() => responded(200, { id: 7 }));
    const missed = runner(host);
    await start(missed, scenario([{ id: 'publish', kind: 'call', operation: 'catalog:PublishProduct', expect: 201 }]));
    expect(missed.calls.steps()[0]).toMatchObject({
      state: 'failed',
      detail: 'Answered 200, not the 201 the step expects.',
    });

    const met = runner(host);
    await start(met, scenario([{ id: 'publish', kind: 'call', operation: 'catalog:PublishProduct', expect: 200 }]));
    expect(stateOf(met)).toEqual(['publish:ok']);

    const unsaved = runner(host);
    await start(
      unsaved,
      scenario([{ id: 'publish', kind: 'call', operation: 'catalog:PublishProduct', save: { product: 'name' } }]),
    );
    expect(unsaved.calls.steps()[0].state).toBe('failed');
  });

  it('reads an operation until its field equals the value, a 404 before the first answer read again', async () => {
    vi.useFakeTimers();
    let reads = 0;
    const { host, sent } = stubHost((request) => {
      if (request.url.endsWith('PlaceOrder')) return responded(201, orderId);
      reads += 1;
      return reads === 1 ? responded(404, {}) : responded(200, { points: reads === 2 ? 10 : 20 });
    });
    const r = runner(host);

    const done = start(
      r,
      scenario([
        { id: 'place', kind: 'call', operation: 'ordering:PlaceOrder', save: { order: '' } },
        {
          id: 'points',
          kind: 'wait',
          operation: 'loyalty:GetAward',
          path: { id: { from: 'order' } },
          expect: 200,
          field: 'points',
          equals: 20,
          within: 60,
        },
      ]),
    );
    await vi.advanceTimersByTimeAsync(DRAIN_POLL_MS * 3);
    await done;

    expect(stateOf(r)).toEqual(['place:ok', 'points:ok']);
    expect(sent.some((s) => s.url === `http://localhost:5000/api/v1/loyalty/orders/${orderId}/points`)).toBe(true);
    expect(r.calls.steps()[1].detail).toBe('Answered 200 with points = 20.');
  });

  it('waits a process out through no instance kept to its state, and times out naming the last read', async () => {
    vi.useFakeTimers();
    let processReads = 0;
    const { host } = stubHost((request) => {
      if (request.url.endsWith('PlaceOrder')) return responded(201, orderId);
      processReads += 1;
      return processReads < 3
        ? responded(404, {})
        : responded(200, { process: 'points-award', id: orderId, state: 'Awarded', since: null, waitsFor: [] });
    });
    const reached = runner(host, [awardProcess]);
    const steps: ScenarioStepSpec[] = [
      { id: 'place', kind: 'call', operation: 'ordering:PlaceOrder', save: { order: '' } },
      { id: 'awarded', kind: 'wait', process: 'points-award', state: 'Awarded', within: 60 },
    ];

    const done = start(reached, scenario(steps));
    await vi.advanceTimersByTimeAsync(DRAIN_POLL_MS * 3);
    await done;
    expect(stateOf(reached)).toEqual(['place:ok', 'awarded:ok']);

    const { host: never } = stubHost((request) =>
      request.url.endsWith('PlaceOrder') ? responded(201, orderId) : responded(404, {}),
    );
    const late = runner(never, [awardProcess]);
    const lapsed = start(late, scenario([steps[0], { ...steps[1], within: 3 } as ScenarioStepSpec]));
    await vi.advanceTimersByTimeAsync(DRAIN_POLL_MS * 3);
    await lapsed;
    expect(late.calls.steps()[1]).toMatchObject({ state: 'failed' });
    expect(late.calls.steps()[1].detail).toContain('Not reached after 3 s. Last read: no instance kept');
  });

  it('sends the cause with its confirmation, and takes the restore after a failed step', async () => {
    const { host, posted } = stubHost(() => responded(500, {}));
    const r = runner(host);

    await start(
      r,
      scenario([
        { id: 'lag', kind: 'cause', runbook: 'outbox-growth', within: 60 },
        { id: 'publish', kind: 'call', operation: 'catalog:PublishProduct' },
        { id: 'after', kind: 'call', operation: 'catalog:PublishProduct' },
        { id: 'unlag', kind: 'restore', runbook: 'outbox-growth', within: 60 },
      ]),
      { lag: 'cause' },
    );

    expect(posted).toEqual(['cause outbox-growth null cause', 'restore outbox-growth']);
    expect(stateOf(r)).toEqual(['lag:ok', 'publish:failed', 'after:pending', 'unlag:ok']);
  });

  it('takes the restore after a Cancel, and restores nothing whose cause the host refused', async () => {
    vi.useFakeTimers();
    const { host, posted } = stubHost(() => responded(200, { points: 0 }));
    const r = runner(host);
    const done = start(
      r,
      scenario([
        { id: 'lag', kind: 'cause', runbook: 'outbox-growth', within: 60 },
        {
          id: 'never',
          kind: 'wait',
          operation: 'loyalty:GetAward',
          path: { id: { value: orderId } },
          field: 'points',
          equals: 1,
          within: 600,
        },
        { id: 'unlag', kind: 'restore', runbook: 'outbox-growth', within: 60 },
      ]),
      { lag: 'cause' },
    );
    await vi.advanceTimersByTimeAsync(DRAIN_POLL_MS);
    r.calls.cancel();
    await vi.advanceTimersByTimeAsync(JOB_POLL_MS);
    await done;
    expect(posted).toEqual(['cause outbox-growth null cause', 'restore outbox-growth']);
    expect(r.calls.steps()[2].state).toBe('ok');

    vi.useRealTimers();
    const refused = stubHost(() => responded(200, {}), { cause: false });
    const s = runner(refused.host);
    await start(
      s,
      scenario([
        { id: 'lag', kind: 'cause', runbook: 'outbox-growth', within: 60 },
        { id: 'unlag', kind: 'restore', runbook: 'outbox-growth', within: 60 },
      ]),
    );
    expect(refused.posted).toEqual(['cause outbox-growth null null']);
    expect(stateOf(s)).toEqual(['lag:failed', 'unlag:skipped']);
  });

  it('fails a restore whose job exits non-zero, which fails the run', async () => {
    const { host } = stubHost(() => responded(200, {}), { exit: 2 });
    const r = runner(host);

    await start(
      r,
      scenario([
        { id: 'lag', kind: 'cause', runbook: 'outbox-growth', within: 60 },
        { id: 'unlag', kind: 'restore', runbook: 'outbox-growth', within: 60 },
      ]),
    );

    expect(stateOf(r)).toEqual(['lag:failed', 'unlag:failed']);
  });

  it("waits for a cancelled cause's job to end before it restores, so the host does not refuse the restore", async () => {
    vi.useFakeTimers();
    const { host, posted } = stubHost(() => responded(200, {}), { causeRuns: 4 });
    const r = runner(host);
    const done = start(
      r,
      scenario([
        { id: 'lag', kind: 'cause', runbook: 'outbox-growth', within: 600 },
        { id: 'unlag', kind: 'restore', runbook: 'outbox-growth', within: 60 },
      ]),
      { lag: 'cause' },
    );
    await vi.advanceTimersByTimeAsync(JOB_POLL_MS);
    r.calls.cancel();
    await vi.advanceTimersByTimeAsync(JOB_POLL_MS * 6);
    await done;

    expect(posted).toEqual(['cause outbox-growth null cause', 'restore outbox-growth']);
    expect(r.calls.steps()[1].state).toBe('ok');
  });

  it('sends no call or wait after a restore that failed, and still takes the later restores', async () => {
    const { host, sent, posted } = stubHost(() => responded(200, {}), { restoreExit: 1 });
    const r = runner(host);

    await start(
      r,
      scenario([
        { id: 'lag', kind: 'cause', runbook: 'outbox-growth', within: 60 },
        { id: 'unlag', kind: 'restore', runbook: 'outbox-growth', within: 60 },
        { id: 'after', kind: 'call', operation: 'catalog:PublishProduct' },
      ]),
      { lag: 'cause' },
    );

    expect(posted).toEqual(['cause outbox-growth null cause', 'restore outbox-growth']);
    expect(stateOf(r)).toEqual(['lag:ok', 'unlag:failed', 'after:pending']);
    expect(sent).toEqual([]);
  });

  it('sends no read after a Cancel pressed while the strip was reading, and sends a null as as the run', async () => {
    let r: ReturnType<typeof runner> | null = null;
    const { host, sent } = stubHost((request) => {
      if (request.url.endsWith('PlaceOrder')) return responded(201, orderId);
      if (request.url.endsWith('/award')) r?.calls.cancel();
      return responded(200, { points: 0 });
    });
    r = runner(host, [awardProcess]);

    await start(
      r,
      scenario([
        { id: 'place', kind: 'call', operation: 'ordering:PlaceOrder', as: null, save: { order: '' } },
        {
          id: 'points',
          kind: 'wait',
          operation: 'loyalty:GetAward',
          path: { id: { from: 'order' } },
          field: 'points',
          equals: 20,
          within: 60,
        },
      ]),
    );

    expect(sent[0].identity?.username).toBe('admin');
    expect(sent.some((s) => s.url.endsWith('/points'))).toBe(false);
  });
});
