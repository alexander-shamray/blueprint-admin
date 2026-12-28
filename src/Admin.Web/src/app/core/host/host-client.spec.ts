import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { HostClient } from './host-client';

describe('HostClient', () => {
  let client: HostClient;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    client = TestBed.inject(HostClient);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('reads the stack', () => {
    let seen: unknown;
    client.stack().subscribe((s) => (seen = s));

    const req = http.expectOne('/api/stack');
    expect(req.request.method).toBe('GET');
    req.flush({ backend: { reachable: true, error: null, services: [] }, reachability: [] });

    expect(seen).toEqual({ backend: { reachable: true, error: null, services: [] }, reachability: [] });
  });

  it('sends the typed confirmation with a wipe', () => {
    client.backendDown(true, 'down -v').subscribe();

    const req = http.expectOne('/api/stack/backend/down');
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ wipeVolumes: true, confirm: 'down -v' });
    req.flush({ id: 'j1', commandLine: 'docker compose down -v', state: 'Running', exitCode: null, startedAt: '' });
  });

  it('sends the typed confirmation with a reset', () => {
    client.backendReset('down -v').subscribe();

    const req = http.expectOne('/api/stack/backend/reset');
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ confirm: 'down -v' });
    req.flush({
      id: 'r1',
      commandLine: 'reset down -v up -d --wait readiness',
      state: 'Running',
      exitCode: null,
      startedAt: '',
    });
  });

  it('follows logs for the named services', () => {
    client.followLogs(['gateway']).subscribe();

    const req = http.expectOne('/api/logs/follow');
    expect(req.request.body).toEqual({ services: ['gateway'] });
    req.flush({ id: 'j2', commandLine: 'docker compose logs -f', state: 'Running', exitCode: null, startedAt: '' });
  });

  it('stops the follow job it names', () => {
    client.stopFollow('j 2').subscribe();

    const req = http.expectOne('/api/logs/follow/j%202/stop');
    expect(req.request.method).toBe('POST');
    req.flush(null, { status: 204, statusText: 'No Content' });
  });

  it('reads a parked queue with a POST, since the read changes the broker', () => {
    client.deadLetters('orders_error').subscribe();

    const req = http.expectOne('/api/broker/dead-letters/orders_error/inspect');
    expect(req.request.method).toBe('POST');
    req.flush({ endpoint: 'orders', messages: [], error: null });
  });

  it('starts the frontend', () => {
    client.frontendStart().subscribe();

    const req = http.expectOne('/api/stack/frontend/start');
    expect(req.request.method).toBe('POST');
    req.flush({ id: 'fe-1', commandLine: 'npm start', state: 'Running', exitCode: null, startedAt: '' });
  });

  it('stops the frontend', () => {
    client.frontendStop().subscribe();

    const req = http.expectOne('/api/stack/frontend/stop');
    expect(req.request.method).toBe('POST');
    req.flush({ id: 'fe-1', commandLine: 'npm start', state: 'Exited', exitCode: -1, startedAt: '' });
  });

  it('builds the client for the emulator', () => {
    client.frontendDeviceBuild().subscribe();

    const req = http.expectOne('/api/stack/frontend/device-build');
    expect(req.request.method).toBe('POST');
    req.flush({
      id: 'dev-1',
      commandLine: 'npm run emulator:android',
      state: 'Running',
      exitCode: null,
      startedAt: '',
    });
  });

  it('starts a load run', () => {
    client.loadRunStart().subscribe();

    const req = http.expectOne('/api/stack/load-run');
    expect(req.request.method).toBe('POST');
    req.flush({
      id: 'load-1',
      commandLine: 'load-run k6 prometheus slo-run token product restock run',
      state: 'Running',
      exitCode: null,
      startedAt: '',
    });
  });

  it('starts a stress run', () => {
    client.stressRunStart({ level: 'high', stop: 'errors' }).subscribe();

    const req = http.expectOne('/api/stack/stress-run');
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ level: 'high', stop: 'errors' });
    req.flush({
      id: 'stress-1',
      commandLine: 'stress-run k6 up settle prometheus run',
      state: 'Running',
      exitCode: null,
      startedAt: '',
    });
  });

  it('stops the stress run', () => {
    client.stressRunStop().subscribe();

    const req = http.expectOne('/api/stack/stress-run/stop');
    expect(req.request.method).toBe('POST');
    req.flush({
      id: 'stress-1',
      commandLine: 'stress-run k6 up settle prometheus run',
      state: 'Exited',
      exitCode: -1,
      startedAt: '',
    });
  });

  it('stops the load run', () => {
    client.loadRunStop().subscribe();

    const req = http.expectOne('/api/stack/load-run/stop');
    expect(req.request.method).toBe('POST');
    req.flush({
      id: 'load-1',
      commandLine: 'load-run k6 prometheus slo-run token product restock run',
      state: 'Exited',
      exitCode: -1,
      startedAt: '',
    });
  });

  it('reads the device lane', () => {
    client.frontendDeviceReads().subscribe();

    const req = http.expectOne('/api/stack/frontend/device-reads');
    expect(req.request.method).toBe('GET');
    req.flush({ checks: [] });
  });

  it('reads the lease and the changes a Scenario may ask for', () => {
    client.lease().subscribe();

    const req = http.expectOne('/api/stack/lease');
    expect(req.request.method).toBe('GET');
    req.flush({ lease: null, changes: [] });
  });

  it('takes a lease with the change, how long to hold it and a label', () => {
    client.leaseAcquire({ changes: ['stop-inventory'], holdSeconds: 120, label: 'a run' }).subscribe();

    const req = http.expectOne('/api/stack/lease');
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ changes: ['stop-inventory'], holdSeconds: 120, label: 'a run' });
    req.flush({});
  });

  it('adds one change to the lease it holds', () => {
    client.leaseAddChange('stop-inventory').subscribe();

    const req = http.expectOne('/api/stack/lease/changes');
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ change: 'stop-inventory' });
    req.flush({});
  });

  it('restores the lease', () => {
    client.leaseRestore().subscribe();

    const req = http.expectOne('/api/stack/lease/restore');
    expect(req.request.method).toBe('POST');
    req.flush({ lease: null, changes: [] });
  });

  it('lists realm users', () => {
    client.identityUsers().subscribe();

    const req = http.expectOne('/api/identity/users');
    expect(req.request.method).toBe('GET');
    req.flush([{ username: 'demo' }]);
  });

  it('mints a token for an identity', () => {
    client.token({ username: 'demo', password: null }).subscribe();

    const req = http.expectOne('/api/identity/token');
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ username: 'demo', password: null });
    req.flush({ username: 'demo', accessToken: 'a.b.c', expiresAt: '', claims: {} });
  });

  it('reads and reloads the operation catalog', () => {
    client.operations().subscribe();
    const read = http.expectOne('/api/catalog/operations');
    expect(read.request.method).toBe('GET');
    read.flush({ sources: [], operations: [] });

    client.reloadOperations().subscribe();
    const reload = http.expectOne('/api/catalog/reload');
    expect(reload.request.method).toBe('POST');
    reload.flush({ sources: [], operations: [] });
  });

  it('accepts a baseline by the service name and the document it was shown', () => {
    client.acceptBaseline('catalog', 'a1b2').subscribe();

    const req = http.expectOne('/api/catalog/baseline/catalog');
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ document: 'a1b2' });
    req.flush({ sources: [], operations: [] });
  });

  it('proxies a request', () => {
    const request = {
      method: 'GET',
      url: 'http://localhost:5000/api/v1/catalog/products/',
      headers: {},
      body: null,
      identity: null,
      correlationId: null,
    };
    client.proxy(request).subscribe();

    const req = http.expectOne('/api/proxy');
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual(request);
    req.flush({ outcome: 'unreached', error: 'refused', elapsedMs: 1, correlationId: 'c' });
  });

  it('reads the broker queues, exchanges and permissions', () => {
    client.brokerQueues().subscribe();
    const queues = http.expectOne('/api/broker/queues');
    expect(queues.request.method).toBe('GET');
    queues.flush({
      reachable: true,
      error: null,
      queues: [],
      projection: { queue: 'ordering-catalog-events', found: false, messages: null, drained: false },
    });

    client.brokerExchanges().subscribe();
    const exchanges = http.expectOne('/api/broker/exchanges');
    expect(exchanges.request.method).toBe('GET');
    exchanges.flush({ reachable: true, error: null, exchanges: [] });

    client.brokerPermissions().subscribe();
    const permissions = http.expectOne('/api/broker/permissions');
    expect(permissions.request.method).toBe('GET');
    permissions.flush({ reachable: true, error: null, permissions: [] });
  });
  it('asks for a trace by correlation id, escaping it, with the window as a query parameter', () => {
    client.trace('demo trace/0001', '2h').subscribe();
    const req = http.expectOne((r) => r.url === '/api/trace/demo%20trace%2F0001');
    expect(req.request.method).toBe('GET');
    expect(req.request.params.get('window')).toBe('2h');
    req.flush({
      correlationId: 'demo trace/0001',
      window: '2h',
      reachable: true,
      error: null,
      traceIds: [],
      tracesTruncated: false,
      warning: null,
      events: [],
    });
  });

  it('reads the golden-signal strip', () => {
    client.telemetryHealth().subscribe();
    const req = http.expectOne('/api/telemetry/health');
    expect(req.request.method).toBe('GET');
    req.flush({ reachable: true, error: null, services: [] });
  });

  it('reads the alert strip', () => {
    client.telemetryAlerts().subscribe();
    const req = http.expectOne('/api/telemetry/alerts');
    expect(req.request.method).toBe('GET');
    req.flush({ reachable: true, error: null, loaded: [], waiting: [] });
  });

  it('omits the window parameter entirely when none is asked for, so the host applies its default', () => {
    client.trace('demo-trace-0001').subscribe();
    const req = http.expectOne('/api/trace/demo-trace-0001');
    expect(req.request.params.keys()).toEqual([]);
    req.flush({
      correlationId: 'demo-trace-0001',
      window: '15m',
      reachable: true,
      error: null,
      traceIds: [],
      tracesTruncated: false,
      warning: null,
      events: [],
    });
  });

  it('reads the workspace with its etag', () => {
    let seen: unknown;
    client.workspace().subscribe((w) => (seen = w));

    http.expectOne('/api/workspace').flush({ version: 1, pages: [], activePageId: null }, { headers: { ETag: '"a"' } });

    expect(seen).toEqual({ workspace: { version: 1, pages: [], activePageId: null }, etag: '"a"', keptAside: null });
  });

  it('reads where the host moved a workspace it could not use, unescaped', () => {
    let seen: { keptAside: string | null } | undefined;
    client.workspace().subscribe((w) => (seen = w));

    http
      .expectOne('/api/workspace')
      .flush(
        { version: 2, pages: [], activePageId: null },
        { headers: { ETag: '"a"', 'Workspace-Kept-Aside': 'C%3A%5C%D0%B4%5Cworkspace.unreadable-1.json' } },
      );

    expect(seen?.keptAside).toBe('C:\\д\\workspace.unreadable-1.json');
  });

  it('imports a workspace document and reads back what is now saved', () => {
    let seen: unknown;
    const workspace = { version: 1, pages: [], activePageId: null };
    client.importWorkspace(workspace).subscribe((w) => (seen = w));

    const req = http.expectOne('/api/workspace/import');
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual(workspace);
    req.flush(workspace, { headers: { ETag: '"i"' } });

    expect(seen).toEqual({ workspace, etag: '"i"' });
  });

  it('saves the workspace over the etag it was based on', () => {
    let seen: unknown;
    const workspace = { version: 1, pages: [], activePageId: null };
    client.saveWorkspace(workspace, '"a"').subscribe((s) => (seen = s));

    const req = http.expectOne('/api/workspace');
    expect(req.request.method).toBe('PUT');
    expect(req.request.headers.get('If-Match')).toBe('"a"');
    expect(req.request.body).toEqual(workspace);
    req.flush(workspace, { headers: { ETag: '"b"' } });

    expect(seen).toEqual({ kind: 'saved', etag: '"b"' });
  });

  it('answers a 412 with what the other tab saved, and lets anything else fail', () => {
    let seen: unknown;
    let failed: unknown;
    const theirs = { version: 1, pages: [], activePageId: 'x' };
    client.saveWorkspace({ version: 1, pages: [], activePageId: null }, '"a"').subscribe((s) => (seen = s));
    http
      .expectOne('/api/workspace')
      .flush(theirs, { status: 412, statusText: 'Precondition Failed', headers: { ETag: '"c"' } });
    expect(seen).toEqual({ kind: 'stale', workspace: theirs, etag: '"c"' });

    client.saveWorkspace(theirs, '"c"').subscribe({ error: (e: unknown) => (failed = e) });
    http.expectOne('/api/workspace').flush({ detail: 'bad' }, { status: 400, statusText: 'Bad Request' });
    expect(failed).toBeTruthy();
  });
});
