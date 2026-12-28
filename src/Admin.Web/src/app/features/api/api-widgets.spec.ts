import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { Router, provideRouter } from '@angular/router';
import { Subject, of, throwError } from 'rxjs';
import { HostClient } from '../../core/host/host-client';
import { ApiCatalogView, ApiOperation, ProxyResult, QueuesView, TokenView } from '../../core/host/host-types';
import { IdentityState } from '../../core/identity/identity-state';
import { firstRender } from '../../first-render-testing';
import { ApiHistory, UUID, clockText } from './api-client';
import { ApiRequestWidget } from './widgets/api-request-widget';
import { Component } from '@angular/core';
import { ApiHistoryWidget } from './widgets/api-history-widget';

/** The page's widgets laid out as the retired screen component laid them out, so these tests keep their fixture. */
@Component({
  imports: [ApiRequestWidget, ApiHistoryWidget],
  template: `
    <app-api-request-widget />
    <h3 class="history-heading">History</h3>
    <app-api-history-widget />
  `,
})
class ApiWidgets {}

function op(partial: Partial<ApiOperation>): ApiOperation {
  return {
    id: 'catalog:GetProducts',
    source: 'catalog',
    name: 'GetProducts',
    method: 'GET',
    url: 'http://localhost:5000/api/v1/catalog/products/',
    pathParameters: [],
    queryParameters: [],
    exampleBody: null,
    hasCommandId: false,
    edgePolicy: 'anonymous',
    available: true,
    ...partial,
  };
}

const catalog: ApiCatalogView = {
  sources: [
    {
      name: 'catalog',
      documentUrl: 'http://localhost:5102/openapi/v1.json',
      available: true,
      error: null,
      changes: null,
    },
    {
      name: 'ordering',
      documentUrl: 'http://localhost:5101/openapi/v1.json',
      available: false,
      error: 'answered 503.',
      changes: null,
    },
  ],
  operations: [
    op({}),
    op({
      id: 'catalog:PublishProduct',
      name: 'PublishProduct',
      method: 'POST',
      edgePolicy: 'authenticated',
      exampleBody: '{"commandId":"00000000-0000-0000-0000-000000000000","name":"Walnut desk"}',
      hasCommandId: true,
    }),
    op({
      id: 'ordering:CancelOrder',
      source: 'ordering',
      name: 'CancelOrder',
      method: 'POST',
      available: false,
      url: 'http://localhost:5000/api/v1/orders/{id}/cancel',
      pathParameters: [{ name: 'id', required: true, type: 'string' }],
    }),
    op({
      id: 'carrier:FindFeedPolls',
      source: 'carrier',
      name: 'FindFeedPolls',
      method: 'POST',
      url: 'http://localhost:5191/__admin/requests/find',
      pathParameters: [{ name: 'orderId', required: true, type: 'string' }],
      exampleBody:
        '{"Methods":["GET"],"Path":{"Matchers":[{"Name":"ExactMatcher","Pattern":"/v1/shipments/crr_SIM-STRANGE-{orderId}/events"}]}}',
    }),
  ],
};

const responded: ProxyResult = {
  outcome: 'responded',
  status: 200,
  headers: { 'Content-Type': ['application/json'] },
  body: '{"items":[]}',
  bodyTruncated: false,
  bodyError: null,
  elapsedMs: 12,
  correlationId: 'corr-1',
};

const drainedView: QueuesView = {
  reachable: true,
  error: null,
  queues: [],
  projection: { queue: 'ordering-catalog-events', found: true, messages: 0, drained: true },
};

const waitingView: QueuesView = {
  ...drainedView,
  projection: { queue: 'ordering-catalog-events', found: true, messages: 2, drained: false },
};

describe('ApiWidgets', async () => {
  let host: {
    operations: ReturnType<typeof vi.fn>;
    reloadOperations: ReturnType<typeof vi.fn>;
    acceptBaseline: ReturnType<typeof vi.fn>;
    proxy: ReturnType<typeof vi.fn>;
    token: ReturnType<typeof vi.fn>;
    tokenClock: ReturnType<typeof vi.fn>;
    identityUsers: ReturnType<typeof vi.fn>;
    brokerQueues: ReturnType<typeof vi.fn>;
  };

  function configure(): void {
    host = {
      operations: vi.fn(() => of(catalog)),
      reloadOperations: vi.fn(() => of(catalog)),
      acceptBaseline: vi.fn(() => of(catalog)),
      proxy: vi.fn(() => of(responded)),
      token: vi.fn(() =>
        of({
          username: 'demo',
          accessToken: 'a.b.c',
          expiresAt: '2026-09-15T08:05:00Z',
          claims: { permission: ['catalog:write'] },
        }),
      ),
      tokenClock: vi.fn((identity: { username: string }) =>
        of({ username: identity.username, held: false, expiresAt: null, renewsAt: null, permissions: [] }),
      ),
      identityUsers: vi.fn(() => of([{ username: 'demo' }, { username: 'browser' }])),
      brokerQueues: vi.fn(() => of(drainedView)),
    };
    TestBed.configureTestingModule({
      imports: [ApiWidgets],
      providers: [
        provideRouter([]),
        { provide: HostClient, useValue: host },
        { provide: UUID, useValue: () => 'fresh-uuid' },
      ],
    });
  }

  beforeEach(configure);

  afterEach(() => vi.useRealTimers());

  /**
   * The request widget with the history widget under it, as the retired API screen laid them out. The tests below
   * are the screen's, from before it was split, so `componentInstance` is the request widget they drive.
   */
  function render() {
    const fixture = TestBed.createComponent(ApiWidgets);
    fixture.detectChanges();
    const widget = fixture.debugElement.query(By.directive(ApiRequestWidget)).componentInstance as ApiRequestWidget;
    return Object.defineProperty(fixture, 'componentInstance', { value: widget }) as unknown as ReturnType<
      typeof TestBed.createComponent<ApiRequestWidget>
    >;
  }

  function click(fixture: ReturnType<typeof render>, name: string): void {
    const button = (Array.from(fixture.nativeElement.querySelectorAll('button')) as HTMLButtonElement[]).find((b) =>
      b.textContent?.trim().startsWith(name),
    );
    button!.click();
    fixture.detectChanges();
  }

  await firstRender(() => {
    configure();
    render();
  });

  describe('token clock', () => {
    const now = Date.parse('2026-10-04T08:00:00Z');
    const held = {
      username: 'demo',
      held: true,
      expiresAt: '2026-10-04T08:04:32Z',
      renewsAt: '2026-10-04T08:04:02Z',
      permissions: ['catalog:write', 'orders:write'],
    };

    it('says how long the held token has left, how long it is reused for, and what it grants', () => {
      expect(clockText(held, now)).toBe(
        "demo's token: 4:32 left, and the next call reuses it for 4:02 more. Grants catalog:write, orders:write.",
      );
    });

    it('says the next call mints a new one once the host stops reusing it, before it expires', () => {
      expect(clockText(held, Date.parse('2026-10-04T08:04:10Z'))).toBe(
        "demo's token: 0:22 left, and the next call mints a new one. Grants catalog:write, orders:write.",
      );
    });

    it('says an expired token, a token never minted and a token with no grants plainly', () => {
      expect(clockText(held, Date.parse('2026-10-04T08:05:00Z'))).toBe(
        "demo's token has expired; the next call mints one. Grants catalog:write, orders:write.",
      );
      expect(clockText({ ...held, held: false, expiresAt: null, renewsAt: null, permissions: [] }, now)).toBe(
        'No token held for demo; the next call mints one.',
      );
      expect(clockText({ ...held, username: 'browser', permissions: [] }, now)).toContain('Grants no permission.');
      expect(clockText(null, now)).toBeNull();
    });

    it("reads the selected user's clock, again after a send, and shows it under the picker", () => {
      host.tokenClock.mockReturnValue(of(held));
      const fixture = render();
      expect(host.tokenClock).toHaveBeenLastCalledWith({ username: 'demo', password: null });
      expect(fixture.nativeElement.querySelector('.token-clock')?.textContent).toContain(
        'Grants catalog:write, orders:write.',
      );
      const reads = host.tokenClock.mock.calls.length;

      click(fixture, 'Send');

      expect(host.tokenClock.mock.calls.length).toBe(reads + 1);
    });

    it('reads no clock for anonymous, and none for a custom identity until it is used', () => {
      const fixture = render();
      const page = fixture.componentInstance;
      page.chooseIdentity('anonymous');
      fixture.detectChanges();
      expect(fixture.nativeElement.querySelector('.token-clock')).toBeNull();

      const reads = host.tokenClock.mock.calls.length;
      page.setCustom('someone', 'pass');
      page.setCustom('someone', 'passw');
      fixture.detectChanges();
      expect(host.tokenClock.mock.calls.length).toBe(reads);
    });
  });

  it('lists operations by source and shows an unavailable source with its error', () => {
    const fixture = render();
    const text = fixture.nativeElement.textContent as string;

    expect(
      Array.from(fixture.nativeElement.querySelectorAll('button.op')).map((b) =>
        (b as HTMLElement).textContent?.trim(),
      ),
    ).toEqual([
      expect.stringContaining('GetProducts'),
      expect.stringContaining('PublishProduct'),
      expect.stringContaining('CancelOrder'),
      expect.stringContaining('FindFeedPolls'),
    ]);
    expect(text).toContain('answered 503.');
    expect(fixture.nativeElement.querySelector('button.op.unavailable')).not.toBeNull();
  });

  it('history keeps no pasted Authorization header, and a restore leaves it to be entered again', () => {
    const fixture = render();
    const page = fixture.componentInstance;
    page.chooseIdentity('anonymous');
    page.headersText.set('Accept: application/json\nauthorization: Bearer pasted.jwt.token');
    click(fixture, 'Send');

    expect(host.proxy.mock.calls[0][0].headers).toEqual({
      Accept: 'application/json',
      authorization: 'Bearer pasted.jwt.token',
    });
    expect(JSON.stringify(TestBed.inject(ApiHistory).entries())).not.toContain('pasted.jwt.token');
    page.headersText.set('');
    (fixture.nativeElement.querySelector('.history li button') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(page.headersText()).toBe('Accept: application/json');
  });

  it('history keeps no Cookie sent or Set-Cookie received, while the live response still shows it', () => {
    host.proxy.mockReturnValue(
      of({ ...responded, headers: { 'Set-Cookie': ['sid=received-secret'], 'Content-Type': ['application/json'] } }),
    );
    const fixture = render();
    const page = fixture.componentInstance;
    page.headersText.set('Cookie: session=sent-secret');
    click(fixture, 'Send');

    expect(page.headerLines()).toContain('Set-Cookie: sid=received-secret');
    const stored = JSON.stringify(TestBed.inject(ApiHistory).entries());
    expect(stored).not.toContain('sent-secret');
    expect(stored).not.toContain('received-secret');
    expect(stored).toContain('application/json');
  });

  it('announces a response politely and an error as an alert', () => {
    const fixture = render();
    const status = fixture.nativeElement.querySelector('[role="status"]') as HTMLElement;
    expect(status).not.toBeNull();
    click(fixture, 'Send');
    expect(status.textContent).toContain('200');

    host.proxy.mockReturnValue(throwError(() => ({ error: { detail: 'boom' } })));
    click(fixture, 'Send');
    expect(fixture.nativeElement.querySelector('.error')?.getAttribute('role')).toBe('alert');
  });

  it('a restored command gets a fresh commandId even after a reload dropped its operation from the catalog', () => {
    let n = 0;
    TestBed.overrideProvider(UUID, { useValue: () => `uuid-${++n}` });
    host.reloadOperations.mockReturnValue(
      of({ ...catalog, operations: catalog.operations.filter((o) => o.id !== 'catalog:PublishProduct') }),
    );
    const fixture = render();
    const page = fixture.componentInstance;
    click(fixture, 'POST PublishProduct');
    click(fixture, 'Send');
    click(fixture, 'Reload');

    (fixture.nativeElement.querySelector('.history li button') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(page.operation()).toBeNull();
    click(fixture, 'Send');

    expect(JSON.parse(host.proxy.mock.calls[1][0].body).commandId).toBe('uuid-2');
  });

  it('a response names the request it answers, so inputs edited while it was pending cannot claim it', () => {
    const pending = new Subject<ProxyResult>();
    host.proxy.mockReturnValue(pending);
    const fixture = render();
    click(fixture, 'Send');
    fixture.componentInstance.chooseIdentity('user:browser');
    pending.next(responded);
    fixture.detectChanges();

    const sent = fixture.nativeElement.querySelector('.response .sent')?.textContent as string;
    expect(sent).toContain('GET');
    expect(sent).toContain('as demo');
  });

  it('marks the selected operation for assistive technology', () => {
    const fixture = render();
    click(fixture, 'POST PublishProduct');

    const current = Array.from(
      fixture.nativeElement.querySelectorAll('button.op[aria-current="true"]'),
    ) as HTMLElement[];
    expect(current.map((b) => b.textContent?.trim())).toEqual([expect.stringContaining('PublishProduct')]);
  });

  it('selecting an operation fills the method, url and example body', () => {
    const fixture = render();
    click(fixture, 'POST PublishProduct');

    const page = fixture.componentInstance;
    expect(page.method()).toBe('POST');
    expect(page.url()).toBe('http://localhost:5000/api/v1/catalog/products/');
    expect(page.body()).toContain('Walnut desk');
  });

  it('sends as the chosen identity with a fresh commandId and shows the response', () => {
    const fixture = render();
    click(fixture, 'POST PublishProduct');
    fixture.componentInstance.correlationId.set('my-corr');
    click(fixture, 'Send');

    expect(host.proxy).toHaveBeenCalledWith({
      method: 'POST',
      url: 'http://localhost:5000/api/v1/catalog/products/',
      headers: {},
      body: '{"commandId":"fresh-uuid","name":"Walnut desk"}',
      identity: { username: 'demo', password: null },
      correlationId: 'my-corr',
    });
    const response = fixture.nativeElement.querySelector('.response') as HTMLElement;
    expect(response.querySelector('.status')?.textContent).toContain('200');
    expect(response.querySelector('.correlation')?.textContent).toContain('corr-1');
    expect(response.querySelector('pre.body')?.textContent).toContain('"items": []');
  });

  it('fills path parameters into the url', () => {
    const fixture = render();
    click(fixture, 'POST CancelOrder');
    fixture.componentInstance.setPathValue('id', 'abc');
    click(fixture, 'Send');

    expect(host.proxy.mock.calls[0][0].url).toBe('http://localhost:5000/api/v1/orders/abc/cancel');
  });

  it('fills a path parameter into the body it sends and keeps the body as typed, also on a restore', () => {
    const fixture = render();
    const page = fixture.componentInstance;
    click(fixture, 'POST FindFeedPolls');
    page.setPathValue('orderId', 'ord-1');
    click(fixture, 'Send');

    expect(JSON.parse(host.proxy.mock.calls[0][0].body).Path.Matchers[0].Pattern).toBe(
      '/v1/shipments/crr_SIM-STRANGE-ord-1/events',
    );
    expect(page.body()).toContain('{orderId}');

    (fixture.nativeElement.querySelectorAll('.history li button')[0] as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(page.body()).toContain('{orderId}');
    page.setPathValue('orderId', 'ord-2');
    click(fixture, 'Send');
    expect(JSON.parse(host.proxy.mock.calls[1][0].body).Path.Matchers[0].Pattern).toBe(
      '/v1/shipments/crr_SIM-STRANGE-ord-2/events',
    );
  });

  it('renders an unreached result differently from a response', () => {
    host.proxy.mockReturnValue(
      of({ outcome: 'unreached', error: 'Connection refused', elapsedMs: 3, correlationId: 'c' }),
    );
    const fixture = render();
    click(fixture, 'Send');

    const response = fixture.nativeElement.querySelector('.response.unreached') as HTMLElement;
    expect(response.textContent).toContain('Connection refused');
  });

  it('shows the problem detail when the host refuses to send', () => {
    host.proxy.mockReturnValue(
      throwError(() => ({ error: { title: 'Request not sent', detail: 'not one of the configured API surfaces' } })),
    );
    const fixture = render();
    click(fixture, 'Send');

    expect(fixture.nativeElement.querySelector('.error')?.textContent).toContain(
      'not one of the configured API surfaces',
    );
  });

  it('keeps a history, newest first, and restores a past response when clicked', () => {
    host.proxy
      .mockReturnValueOnce(of(responded))
      .mockReturnValueOnce(of({ ...responded, status: 403, body: '', correlationId: 'corr-2' }));
    const fixture = render();
    click(fixture, 'Send');
    click(fixture, 'Send');

    const rows = Array.from(fixture.nativeElement.querySelectorAll('.history li button')) as HTMLButtonElement[];
    expect(rows.map((r) => r.textContent)).toEqual([expect.stringContaining('403'), expect.stringContaining('200')]);

    rows[1].click();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.response .correlation')?.textContent).toContain('corr-1');
  });

  it('restoring an entry restores its operation and headers, so Send mints a fresh commandId for it', () => {
    let n = 0;
    TestBed.overrideProvider(UUID, { useValue: () => `uuid-${++n}` });
    const fixture = render();
    const page = fixture.componentInstance;
    click(fixture, 'POST PublishProduct');
    page.headersText.set('Accept-Language: en');
    click(fixture, 'Send');

    click(fixture, 'GET GetProducts');
    page.headersText.set('');
    page.setQueryValue('limit', '5');
    (fixture.nativeElement.querySelector('.history li button') as HTMLButtonElement).click();
    fixture.detectChanges();

    expect(page.selectedId()).toBe('catalog:PublishProduct');
    expect(page.headersText()).toBe('Accept-Language: en');
    expect(page.queryValues()).toEqual({});
    click(fixture, 'Send');

    const resent = host.proxy.mock.calls[1][0];
    expect(resent.url).toBe('http://localhost:5000/api/v1/catalog/products/');
    expect(resent.headers).toEqual({ 'Accept-Language': 'en' });
    expect(JSON.parse(resent.body).commandId).toBe('uuid-2');
  });

  it('restoring an entry restores its url template and parameter values, so editing one changes what is sent', () => {
    const fixture = render();
    const page = fixture.componentInstance;
    click(fixture, 'POST CancelOrder');
    page.setPathValue('id', 'abc');
    click(fixture, 'Send');
    click(fixture, 'GET GetProducts');
    page.setQueryValue('limit', '5');
    click(fixture, 'Send');

    click(fixture, 'GET GetProducts');
    (fixture.nativeElement.querySelectorAll('.history li button')[1] as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(page.url()).toBe('http://localhost:5000/api/v1/orders/{id}/cancel');
    expect(page.pathValues()).toEqual({ id: 'abc' });
    page.setPathValue('id', 'def');
    click(fixture, 'Send');
    expect(host.proxy.mock.calls[2][0].url).toBe('http://localhost:5000/api/v1/orders/def/cancel');

    (fixture.nativeElement.querySelectorAll('.history li button')[1] as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(page.queryValues()).toEqual({ limit: '5' });
    page.setQueryValue('limit', '6');
    click(fixture, 'Send');
    expect(host.proxy.mock.calls[3][0].url).toBe('http://localhost:5000/api/v1/catalog/products/?limit=6');
  });

  it('restoring an entry during a send keeps the send: its late response goes to history, not the pane', () => {
    const fixture = render();
    click(fixture, 'Send');
    const subject = new Subject<ProxyResult>();
    host.proxy.mockReturnValue(subject);
    click(fixture, 'Send');

    (fixture.nativeElement.querySelector('.history li button') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(subject.observed).toBe(true);
    expect(fixture.nativeElement.querySelector('button.send')?.disabled).toBe(false);
    subject.next({ ...responded, status: 500, correlationId: 'late' });
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('.response .correlation')?.textContent).toContain('corr-1');
    const rows = Array.from(fixture.nativeElement.querySelectorAll('.history li button')) as HTMLButtonElement[];
    expect(rows.map((r) => r.textContent)).toEqual([expect.stringContaining('500'), expect.stringContaining('200')]);
  });

  it('leaving the screen forgets a custom password; returning shows the username and a blank password, as will be sent', () => {
    const first = render();
    first.componentInstance.setCustom('alice', 's3cret');
    first.destroy();

    expect(TestBed.inject(IdentityState).choice()).toEqual({ kind: 'custom', username: 'alice', password: '' });
    const page = render().componentInstance;
    expect(page.customUsername()).toBe('alice');
    expect(page.customPassword()).toBe('');
  });

  it('restoring an entry restores the identity it was sent as', () => {
    const fixture = render();
    const page = fixture.componentInstance;
    page.chooseIdentity('anonymous');
    click(fixture, 'Send');
    page.setCustom('alice', 's3cret');
    click(fixture, 'Send');
    page.chooseIdentity('user:demo');

    const rows = Array.from(fixture.nativeElement.querySelectorAll('.history li button')) as HTMLButtonElement[];
    rows[1].click();
    fixture.detectChanges();
    expect(page.identityValue()).toBe('anonymous');
    click(fixture, 'Send');
    expect(host.proxy.mock.calls[2][0].identity).toBeNull();

    expect(JSON.stringify(TestBed.inject(ApiHistory).entries())).not.toContain('s3cret');
    (fixture.nativeElement.querySelectorAll('.history li button')[1] as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(page.identity.choice()).toEqual({ kind: 'custom', username: 'alice', password: '' });
    expect(page.customUsername()).toBe('alice');
    expect(page.customPassword()).toBe('');
  });

  it('changing identity drops a token still on its way for the previous one', () => {
    const pending = new Subject<TokenView>();
    host.token.mockReturnValue(pending);
    const fixture = render();
    click(fixture, 'Show token');

    fixture.componentInstance.chooseIdentity('user:browser');
    pending.next({
      username: 'demo',
      accessToken: 'a.b.c',
      expiresAt: '2026-09-15T08:05:00Z',
      claims: { permission: ['catalog:write'] },
    });
    fixture.detectChanges();

    expect(fixture.componentInstance.token()).toBeNull();
    expect(fixture.nativeElement.querySelector('.claims')).toBeNull();
  });

  it('refuses to send or show a token for a custom identity with no username', () => {
    const fixture = render();
    const page = fixture.componentInstance;
    page.setCustom('  ', 'pw');
    click(fixture, 'Send');

    expect(host.proxy).not.toHaveBeenCalled();
    expect(fixture.nativeElement.querySelector('.error')?.textContent).toContain(
      'Enter a username for the custom identity.',
    );

    page.error.set(null);
    click(fixture, 'Show token');
    expect(host.token).not.toHaveBeenCalled();
    expect(fixture.nativeElement.querySelector('.error')?.textContent).toContain(
      'Enter a username for the custom identity.',
    );
  });

  it('shows a repeated response header as one line per value', () => {
    host.proxy.mockReturnValue(
      of({ ...responded, headers: { 'Set-Cookie': ['a=1; Expires=Wed, 16 Sep 2026 08:00:00 GMT', 'b=2'] } }),
    );
    const fixture = render();
    click(fixture, 'Send');

    expect(fixture.componentInstance.headerLines()).toEqual([
      'Set-Cookie: a=1; Expires=Wed, 16 Sep 2026 08:00:00 GMT',
      'Set-Cookie: b=2',
    ]);
  });

  it('a new send clears the previous response, so a refused one is not shown beside it', () => {
    const fixture = render();
    click(fixture, 'Send');
    expect(fixture.nativeElement.querySelector('.response')).not.toBeNull();

    fixture.componentInstance.headersText.set('not a header');
    click(fixture, 'Send');
    expect(fixture.nativeElement.querySelector('.error')).not.toBeNull();
    expect(fixture.nativeElement.querySelector('.response')).toBeNull();

    fixture.componentInstance.headersText.set('');
    host.proxy.mockReturnValue(throwError(() => ({ error: { detail: 'not sent' } })));
    click(fixture, 'Send');
    expect(fixture.nativeElement.querySelector('.response')).toBeNull();
    expect(fixture.nativeElement.querySelectorAll('.history li')).toHaveLength(1);
  });

  it('notes a body that broke off after the response began', () => {
    host.proxy.mockReturnValue(of({ ...responded, body: '{"items":[', bodyError: 'The response ended prematurely.' }));
    const fixture = render();
    click(fixture, 'Send');

    expect(fixture.nativeElement.querySelector('.response .body-error')?.textContent).toContain(
      'The response ended prematurely.',
    );
  });

  it('shows the token claims for the chosen identity', () => {
    const fixture = render();
    click(fixture, 'Show token');

    expect(host.token).toHaveBeenCalledWith({ username: 'demo', password: null });
    expect(fixture.nativeElement.querySelector('.claims')?.textContent).toContain('catalog:write');
    expect(fixture.nativeElement.querySelector('.access-token')?.textContent).toContain('a.b.c');
    expect(fixture.nativeElement.querySelector('.expires')?.textContent).toContain('2026-09-15T08:05:00Z');
  });

  describe('document changes since the kept baseline', () => {
    const none = {
      operationsAdded: [],
      operationsRemoved: [],
      statusesAdded: [],
      statusesRemoved: [],
      fieldsAdded: [],
      fieldsRemoved: [],
      document: 'a1b2',
      error: null,
    };
    const withChanges = (changes: object): ApiCatalogView => ({
      ...catalog,
      sources: [
        {
          ...catalog.sources[0],
          changes: { baselineAt: '2026-10-01T09:30:00Z', baselineTaken: false, ...none, ...changes },
        },
        catalog.sources[1],
      ],
    });
    const contract = (fixture: { nativeElement: HTMLElement }) =>
      (fixture.nativeElement.querySelector('.tree section') as HTMLElement).textContent?.replace(/\s+/g, ' ') ?? '';

    it('lists what moved, in words, with an action that accepts the current document', () => {
      host.operations.mockReturnValue(
        of(
          withChanges({
            fieldsAdded: ['ProductSummaryDto.quantityAvailable'],
            operationsRemoved: ['DELETE /v1/catalog/products/'],
          }),
        ),
      );
      host.acceptBaseline.mockReturnValue(of(withChanges({})));
      const fixture = render();

      expect(contract(fixture)).toContain('changed since 2026-10-01');
      const lines = Array.from(
        fixture.nativeElement.querySelectorAll('.contract-changes li') as NodeListOf<HTMLElement>,
      ).map((l) => l.textContent);
      expect(lines).toEqual([
        'removed operation DELETE /v1/catalog/products/',
        'added field ProductSummaryDto.quantityAvailable',
      ]);

      click(fixture, 'Accept as baseline');

      expect(host.acceptBaseline).toHaveBeenCalledWith('catalog', 'a1b2');
      expect(fixture.nativeElement.querySelector('.contract-changes')).toBeNull();
      expect(contract(fixture)).toContain('unchanged since 2026-10-01');
    });

    it('says a first sight of the service became its baseline', () => {
      host.operations.mockReturnValue(of(withChanges({ baselineTaken: true })));
      const fixture = render();

      expect(contract(fixture)).toContain('document kept as the baseline at 2026-10-01');
      expect(fixture.nativeElement.querySelector('.contract-changes')).toBeNull();
    });

    it('shows a baseline it could not read as an error rather than as unchanged', () => {
      host.operations.mockReturnValue(
        of(
          withChanges({
            baselineAt: null,
            error: 'The kept document for catalog could not be read or written: denied',
          }),
        ),
      );
      const fixture = render();

      expect(fixture.nativeElement.querySelector('.contract-error')?.textContent).toContain(
        'could not be read or written',
      );
      expect(contract(fixture)).not.toContain('unchanged');
    });
  });

  it('reloads the catalog', () => {
    const fixture = render();
    click(fixture, 'Reload');

    expect(host.reloadOperations).toHaveBeenCalled();
  });

  it('a reload that succeeds after one that failed clears the error', () => {
    host.reloadOperations.mockReturnValueOnce(throwError(() => ({ message: 'down' })));
    const fixture = render();
    click(fixture, 'Reload');
    expect(fixture.nativeElement.querySelector('.error')?.textContent).toContain('down');

    click(fixture, 'Reload');
    expect(fixture.nativeElement.querySelector('.error')).toBeNull();
  });

  it('selecting another operation clears a previous error and response', () => {
    host.proxy.mockReturnValueOnce(throwError(() => ({ error: { detail: 'boom' } })));
    const fixture = render();
    click(fixture, 'Send');
    expect(fixture.nativeElement.querySelector('.error')).not.toBeNull();

    host.proxy.mockReturnValue(of(responded));
    click(fixture, 'POST PublishProduct');

    expect(fixture.nativeElement.querySelector('.error')).toBeNull();

    // A response on screen, then another operation: left there, it would read as the new operation's.
    click(fixture, 'Send');
    expect(fixture.nativeElement.querySelector('.response')).not.toBeNull();
    click(fixture, 'GET GetProducts');

    expect(fixture.nativeElement.querySelector('.response')).toBeNull();
  });

  it('selecting another operation during a send keeps the send: its late response goes to history, not the pane', () => {
    const subject = new Subject<ProxyResult>();
    host.proxy.mockReturnValue(subject);
    const fixture = render();
    click(fixture, 'Send');
    click(fixture, 'POST PublishProduct');
    expect(subject.observed).toBe(true);
    expect(fixture.nativeElement.querySelector('button.send')?.disabled).toBe(false);

    subject.next(responded);
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('.response')).toBeNull();
    expect(fixture.nativeElement.querySelectorAll('.history li')).toHaveLength(1);
  });

  it('a send started after the editor moved on still records the earlier one, and only the current one fills the pane', () => {
    const first = new Subject<ProxyResult>();
    const second = new Subject<ProxyResult>();
    host.proxy.mockReturnValueOnce(first).mockReturnValueOnce(second);
    const fixture = render();
    click(fixture, 'Send');
    click(fixture, 'POST PublishProduct');
    click(fixture, 'Send');

    second.next({ ...responded, correlationId: 'second' });
    first.next({ ...responded, status: 201, correlationId: 'first' });
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('.response .correlation')?.textContent).toContain('second');
    expect(fixture.nativeElement.querySelectorAll('.history li')).toHaveLength(2);
    expect(fixture.nativeElement.querySelector('button.send')?.disabled).toBe(false);
  });

  it('after a successful PublishProduct it watches ordering-catalog-events until it drains', async () => {
    vi.useFakeTimers();
    host.brokerQueues.mockReturnValueOnce(of(waitingView)).mockReturnValue(of(drainedView));
    const fixture = render();
    fixture.componentInstance.chooseIdentity('user:demo');
    fixture.componentInstance.select(catalog.operations[1]);

    fixture.componentInstance.send();
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.response app-drained-indicator')?.textContent).toContain('[waiting]');

    await vi.advanceTimersByTimeAsync(2000);
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.response app-drained-indicator')?.textContent).toContain('[drained]');

    await vi.advanceTimersByTimeAsync(10000);
    expect(host.brokerQueues).toHaveBeenCalledTimes(2);
  });

  it('does not call the queue drained on a first read that may be earlier than the event', async () => {
    vi.useFakeTimers();
    host.brokerQueues
      .mockReturnValueOnce(of(drainedView))
      .mockReturnValueOnce(of(waitingView))
      .mockReturnValue(of(drainedView));
    const fixture = render();
    fixture.componentInstance.select(catalog.operations[1]);
    const shown = (): string | undefined => {
      fixture.detectChanges();
      return fixture.nativeElement.querySelector('.response app-drained-indicator')?.textContent;
    };

    fixture.componentInstance.send();
    await vi.advanceTimersByTimeAsync(0);
    expect(shown()).toBeUndefined();
    await vi.advanceTimersByTimeAsync(2000);
    expect(shown()).toContain('[waiting]');
    await vi.advanceTimersByTimeAsync(2000);
    expect(shown()).toContain('[drained]');

    await vi.advanceTimersByTimeAsync(10_000);
    expect(host.brokerQueues).toHaveBeenCalledTimes(3);
  });

  it('calls the queue drained when a second read finds it empty too', async () => {
    vi.useFakeTimers();
    const fixture = render();
    fixture.componentInstance.select(catalog.operations[1]);

    fixture.componentInstance.send();
    await vi.advanceTimersByTimeAsync(2000);
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('.response app-drained-indicator')?.textContent).toContain('[drained]');
    await vi.advanceTimersByTimeAsync(10_000);
    expect(host.brokerQueues).toHaveBeenCalledTimes(2);
  });

  it('reads no broker after a send that is not PublishProduct', async () => {
    vi.useFakeTimers();
    const fixture = render();
    fixture.componentInstance.select(catalog.operations[0]);

    fixture.componentInstance.send();
    await vi.advanceTimersByTimeAsync(5000);
    fixture.detectChanges();

    expect(host.brokerQueues).not.toHaveBeenCalled();
    expect(fixture.nativeElement.querySelector('app-drained-indicator')).toBeNull();
  });

  it('reads no broker after a PublishProduct the platform refused', async () => {
    vi.useFakeTimers();
    host.proxy.mockReturnValue(of({ ...responded, status: 403 }));
    const fixture = render();
    fixture.componentInstance.select(catalog.operations[1]);

    fixture.componentInstance.send();
    await vi.advanceTimersByTimeAsync(5000);

    expect(host.brokerQueues).not.toHaveBeenCalled();
  });

  it('selecting another operation stops watching and hides the indicator', async () => {
    vi.useFakeTimers();
    host.brokerQueues.mockReturnValue(of(waitingView));
    const fixture = render();
    fixture.componentInstance.select(catalog.operations[1]);
    fixture.componentInstance.send();
    await vi.advanceTimersByTimeAsync(0);

    fixture.componentInstance.select(catalog.operations[0]);
    host.brokerQueues.mockClear();
    await vi.advanceTimersByTimeAsync(10000);
    fixture.detectChanges();

    expect(host.brokerQueues).not.toHaveBeenCalled();
    expect(fixture.componentInstance.projection()).toBeNull();
  });

  it('stops watching after two minutes even if the queue never drains', async () => {
    vi.useFakeTimers();
    host.brokerQueues.mockReturnValue(of(waitingView));
    const fixture = render();
    fixture.componentInstance.select(catalog.operations[1]);
    fixture.componentInstance.send();

    await vi.advanceTimersByTimeAsync(120_000);
    host.brokerQueues.mockClear();
    await vi.advanceTimersByTimeAsync(10000);

    expect(host.brokerQueues).not.toHaveBeenCalled();
    expect(fixture.componentInstance.projection()?.drained).toBe(false);
  });

  it('says so when the broker cannot be read after a publish, and polls no more', async () => {
    vi.useFakeTimers();
    host.brokerQueues.mockReturnValue(
      of({ ...drainedView, reachable: false, error: 'service "rabbitmq" is not running' }),
    );
    const fixture = render();
    fixture.componentInstance.select(catalog.operations[1]);

    fixture.componentInstance.send();
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('.response')?.textContent).toContain(
      'Could not read the broker to say whether ordering-catalog-events has drained: service "rabbitmq" is not running',
    );
    expect(fixture.nativeElement.querySelector('app-drained-indicator')).toBeNull();
    expect(fixture.nativeElement.querySelector('.response .note')?.getAttribute('role')).toBe('alert');

    host.brokerQueues.mockClear();
    await vi.advanceTimersByTimeAsync(10_000);
    expect(host.brokerQueues).not.toHaveBeenCalled();
  });

  it('stops after an undeclared-queue answer, leaving the indicator on screen', async () => {
    vi.useFakeTimers();
    const notFoundView: QueuesView = {
      ...drainedView,
      projection: { queue: 'ordering-catalog-events', found: false, messages: null, drained: false },
    };
    host.brokerQueues.mockReturnValue(of(notFoundView));
    const fixture = render();
    fixture.componentInstance.select(catalog.operations[1]);

    fixture.componentInstance.send();
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('app-drained-indicator')?.textContent).toContain('[not declared]');

    host.brokerQueues.mockClear();
    await vi.advanceTimersByTimeAsync(10_000);
    expect(host.brokerQueues).not.toHaveBeenCalled();
  });

  it('says when the two-minute cap ended the watch', async () => {
    vi.useFakeTimers();
    host.brokerQueues.mockReturnValue(of(waitingView));
    const fixture = render();
    fixture.componentInstance.select(catalog.operations[1]);
    fixture.componentInstance.send();

    await vi.advanceTimersByTimeAsync(120_000);
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('.response')?.textContent).toContain(
      'Stopped watching after 2 minutes; the Broker screen shows the queue.',
    );
    expect(fixture.nativeElement.querySelector('.response .note')?.getAttribute('role')).toBe('status');

    host.brokerQueues.mockClear();
    await vi.advanceTimersByTimeAsync(10_000);
    expect(host.brokerQueues).not.toHaveBeenCalled();
    expect(fixture.componentInstance.projection()?.drained).toBe(false);
  });

  it('cancels a still-open poll when the two-minute cap ends the watch', async () => {
    vi.useFakeTimers();
    const openPoll = new Subject<QueuesView>();
    host.brokerQueues.mockReturnValueOnce(of(waitingView)).mockReturnValue(openPoll);
    const fixture = render();
    fixture.componentInstance.select(catalog.operations[1]);
    fixture.componentInstance.send();
    await vi.advanceTimersByTimeAsync(0);

    await vi.advanceTimersByTimeAsync(2000);
    expect(openPoll.observed).toBe(true);

    await vi.advanceTimersByTimeAsync(118_000);
    fixture.detectChanges();

    expect(openPoll.observed).toBe(false);
    expect(fixture.nativeElement.querySelector('.response')?.textContent).toContain(
      'Stopped watching after 2 minutes; the Broker screen shows the queue.',
    );

    openPoll.next(drainedView);
    fixture.detectChanges();
    expect(fixture.componentInstance.projection()?.drained).toBe(false);
  });

  it('does not say the cap ended the watch when the queue drains first', async () => {
    vi.useFakeTimers();
    host.brokerQueues.mockReturnValueOnce(of(waitingView)).mockReturnValue(of(drainedView));
    const fixture = render();
    fixture.componentInstance.select(catalog.operations[1]);
    fixture.componentInstance.send();
    await vi.advanceTimersByTimeAsync(0);

    await vi.advanceTimersByTimeAsync(2000);
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('.response')?.textContent).not.toContain(
      'Stopped watching after 2 minutes',
    );
  });

  it('a host error while watching clears the old indicator', async () => {
    vi.useFakeTimers();
    host.brokerQueues
      .mockReturnValueOnce(of(waitingView))
      .mockReturnValueOnce(throwError(() => ({ error: { detail: 'boom' } })));
    const fixture = render();
    fixture.componentInstance.select(catalog.operations[1]);
    fixture.componentInstance.send();
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('app-drained-indicator')).not.toBeNull();

    await vi.advanceTimersByTimeAsync(2000);
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('.response')?.textContent).toContain(
      'Could not read the broker to say whether ordering-catalog-events has drained: boom',
    );
    expect(fixture.nativeElement.querySelector('app-drained-indicator')).toBeNull();
  });

  it('reads no broker after a PublishProduct sent from another source', async () => {
    vi.useFakeTimers();
    const otherSource = op({
      id: 'ordering:PublishProduct',
      source: 'ordering',
      name: 'PublishProduct',
      method: 'POST',
    });
    host.operations.mockReturnValue(of({ ...catalog, operations: [...catalog.operations, otherSource] }));
    const fixture = render();
    fixture.componentInstance.selectedId.set(otherSource.id);

    fixture.componentInstance.send();
    await vi.advanceTimersByTimeAsync(5000);

    expect(host.brokerQueues).not.toHaveBeenCalled();
    expect(fixture.nativeElement.querySelector('app-drained-indicator')).toBeNull();
  });
  it('offers Trace this call on a sent request and navigates to the correlation id', () => {
    const fixture = render();
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    fixture.componentInstance.chooseIdentity('anonymous');
    click(fixture, 'Send');

    const button = fixture.nativeElement.querySelector('button.trace-call') as HTMLButtonElement;
    expect(button.getAttribute('aria-label')).toBe('Trace correlation id corr-1');
    button.click();

    expect(navigate).toHaveBeenCalledWith(['/trace', 'corr-1']);
  });

  it('offers Trace this call when the platform never answered, because the request still went out', () => {
    host.proxy.mockReturnValue(
      of({ outcome: 'unreached', error: 'Connection refused', elapsedMs: 3, correlationId: 'corr-9', sent: true }),
    );
    const fixture = render();
    fixture.componentInstance.chooseIdentity('anonymous');
    click(fixture, 'Send');

    expect(fixture.nativeElement.querySelector('button.trace-call')).not.toBeNull();
  });

  it('offers no Trace this call when Keycloak refused the identity, because nothing was sent', () => {
    host.proxy.mockReturnValue(of({ outcome: 'tokenRejected', status: 401, body: 'nope', correlationId: 'corr-2' }));
    const fixture = render();
    fixture.componentInstance.chooseIdentity('anonymous');
    click(fixture, 'Send');

    expect(fixture.nativeElement.textContent).toContain('Keycloak refused the identity');
    expect(fixture.nativeElement.querySelector('button.trace-call')).toBeNull();
  });
  it('offers no Trace this call when Keycloak was unreachable, because the request never went out', () => {
    host.proxy.mockReturnValue(
      of({
        outcome: 'unreached',
        error: 'Keycloak did not answer: refused',
        elapsedMs: 3,
        correlationId: 'corr-8',
        sent: false,
      }),
    );
    const fixture = render();
    fixture.componentInstance.chooseIdentity('anonymous');
    click(fixture, 'Send');

    expect(fixture.nativeElement.textContent).toContain('Keycloak did not answer');
    expect(fixture.nativeElement.querySelector('button.trace-call')).toBeNull();
  });
});
