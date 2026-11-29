import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { SCREENS } from '../screens';
import { builtInWidgets, defaultWorkspace } from './built-in-pages';
import { WidgetSessionStore } from './widget-session-store';
import { KEEPALIVE_MAX_BYTES, SAVE_DELAY_MS, WorkspaceService } from './workspace-service';
import { PAGE_ROWS, Workspace } from './workspace-types';

describe('WorkspaceService', () => {
  let service: WorkspaceService;
  let http: HttpTestingController;

  beforeEach(() => {
    vi.useFakeTimers();
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    service = TestBed.inject(WorkspaceService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    http.verify();
    vi.useRealTimers();
  });

  function load(workspace: Workspace = defaultWorkspace(), etag = '"e1"'): void {
    service.load();
    http.expectOne('/api/workspace').flush(workspace, { headers: { ETag: etag } });
  }

  function expectSave(etag: string) {
    const req = http.expectOne((r) => r.method === 'PUT' && r.url === '/api/workspace');
    expect(req.request.headers.get('If-Match')).toBe(etag);
    return req;
  }

  it('reads the workspace and the etag a save must name', () => {
    load();
    expect(service.loaded()).toBe(true);
    expect(service.pages().map((p) => p.id)).toEqual(SCREENS.map((s) => s.path));
  });

  it('adds a built-in page a saved workspace lacks, so the defaults stay one click away', () => {
    const saved = defaultWorkspace();
    saved.pages = saved.pages.filter((p) => p.builtIn !== 'mail');
    load(saved);
    expect(service.pages().at(-1)?.builtIn).toBe('mail');
  });

  it('replaces a legacy screen widget it reads, says which pages changed until dismissed, and saves that once', () => {
    // Phase 6 (§5.3): a phase-1 page the operator saved, as the host hands it on at version 2.
    const saved = defaultWorkspace();
    saved.pages = saved.pages.map((p) =>
      p.id === 'mail'
        ? {
            ...p,
            title: 'Inbox',
            widgets: [{ id: 'old', type: 'legacy', x: 0, y: 0, cols: 24, rows: 16, config: { screen: 'mail' } }],
          }
        : p,
    );
    load(saved);

    expect(service.retired()).toEqual(['Inbox']);
    const mail = service.pages().find((p) => p.id === 'mail')!;
    expect(mail.widgets?.map((w) => w.type)).toEqual(builtInWidgets('mail').map((w) => w.type));
    vi.advanceTimersByTime(SAVE_DELAY_MS);
    const req = expectSave('"e1"');
    const sent = req.request.body as Workspace;
    expect(sent.pages.flatMap((p) => p.widgets ?? []).map((w) => w.type)).not.toContain('legacy');
    req.flush(null, { headers: { ETag: '"e2"' } });

    service.dismissRetired();
    expect(service.retired()).toEqual([]);
  });

  it('reads a workspace with nothing to retire without saving it or saying anything', () => {
    load();
    vi.advanceTimersByTime(SAVE_DELAY_MS * 2);
    http.expectNone((r) => r.method === 'PUT');
    expect(service.retired()).toEqual([]);
  });

  it('saves once, about a second after the last of several changes', () => {
    load();
    service.renamePage('stack', 'One');
    vi.advanceTimersByTime(SAVE_DELAY_MS / 2);
    service.renamePage('stack', 'Two');
    vi.advanceTimersByTime(SAVE_DELAY_MS - 1);
    http.expectNone((r) => r.method === 'PUT');
    expect(service.saveState().kind).toBe('pending');

    vi.advanceTimersByTime(1);
    const req = expectSave('"e1"');
    expect((req.request.body as Workspace).pages[0].title).toBe('Two');
    req.flush(null, { headers: { ETag: '"e2"' } });
    expect(service.saveState().kind).toBe('saved');

    service.renamePage('stack', 'Three');
    vi.advanceTimersByTime(SAVE_DELAY_MS);
    expectSave('"e2"').flush(null, { headers: { ETag: '"e3"' } });
  });

  it('never saves while a widget is being dragged, and saves what the drag left', () => {
    load();
    service.setDragging(true);
    service.setWidgets(
      'stack',
      builtInWidgets('stack').map((w) => ({ ...w, cols: 12 })),
    );
    vi.advanceTimersByTime(SAVE_DELAY_MS * 5);
    http.expectNone((r) => r.method === 'PUT');

    service.setDragging(false);
    vi.advanceTimersByTime(SAVE_DELAY_MS);
    const req = expectSave('"e1"');
    expect((req.request.body as Workspace).pages[0].widgets?.[0].cols).toBe(12);
    req.flush(null, { headers: { ETag: '"e2"' } });
  });

  it('saves again when a change lands while a save is in flight', () => {
    load();
    service.renamePage('stack', 'One');
    vi.advanceTimersByTime(SAVE_DELAY_MS);
    const first = expectSave('"e1"');
    service.renamePage('stack', 'Two');
    vi.advanceTimersByTime(SAVE_DELAY_MS);
    http.expectNone((r) => r.method === 'PUT');

    first.flush(null, { headers: { ETag: '"e2"' } });
    vi.advanceTimersByTime(SAVE_DELAY_MS);
    const second = expectSave('"e2"');
    expect((second.request.body as Workspace).pages[0].title).toBe('Two');
    second.flush(null, { headers: { ETag: '"e3"' } });
  });

  it('says a failed save, and retries on request', () => {
    load();
    service.renamePage('stack', 'One');
    vi.advanceTimersByTime(SAVE_DELAY_MS);
    expectSave('"e1"').flush({ detail: 'disk full' }, { status: 500, statusText: 'Server Error' });
    expect(service.saveState()).toEqual({ kind: 'failed', message: 'disk full' });

    service.retry();
    vi.advanceTimersByTime(0);
    expectSave('"e1"').flush(null, { headers: { ETag: '"e2"' } });
    expect(service.saveState().kind).toBe('saved');
  });

  it('holds a 412 until the operator takes the saved workspace', () => {
    load();
    service.renamePage('stack', 'Mine');
    vi.advanceTimersByTime(SAVE_DELAY_MS);
    const theirs = defaultWorkspace();
    theirs.pages[0].title = 'Theirs';
    expectSave('"e1"').flush(theirs, { status: 412, statusText: 'Precondition Failed', headers: { ETag: '"e9"' } });
    expect(service.saveState().kind).toBe('conflict');

    service.renamePage('stack', 'Later');
    vi.advanceTimersByTime(SAVE_DELAY_MS * 3);
    http.expectNone((r) => r.method === 'PUT');

    service.resolveConflict('theirs');
    expect(service.pages()[0].title).toBe('Theirs');
    expect(service.saveState().kind).toBe('saved');
    service.renamePage('stack', 'Next');
    vi.advanceTimersByTime(SAVE_DELAY_MS);
    expectSave('"e9"').flush(null, { headers: { ETag: '"e10"' } });
  });

  it('does not let a timer armed during a save send over the 412 that save met', () => {
    load();
    service.renamePage('stack', 'One');
    vi.advanceTimersByTime(SAVE_DELAY_MS);
    const first = expectSave('"e1"');
    service.renamePage('stack', 'Two');
    vi.advanceTimersByTime(SAVE_DELAY_MS / 2);
    first.flush(defaultWorkspace(), { status: 412, statusText: 'Precondition Failed', headers: { ETag: '"e9"' } });
    expect(service.saveState().kind).toBe('conflict');

    vi.advanceTimersByTime(SAVE_DELAY_MS * 3);
    http.expectNone((r) => r.method === 'PUT');
    expect(service.saveState().kind).toBe('conflict');
  });

  it('saves this tab over a 412 when the operator keeps it', () => {
    load();
    service.renamePage('stack', 'Mine');
    vi.advanceTimersByTime(SAVE_DELAY_MS);
    expectSave('"e1"').flush(defaultWorkspace(), {
      status: 412,
      statusText: 'Precondition Failed',
      headers: { ETag: '"e9"' },
    });

    service.resolveConflict('mine');
    vi.advanceTimersByTime(0);
    const req = expectSave('"e9"');
    expect((req.request.body as Workspace).pages[0].title).toBe('Mine');
    req.flush(null, { headers: { ETag: '"e10"' } });
    expect(service.saveState().kind).toBe('saved');
  });

  it('sends nothing when the workspace could not be read', () => {
    service.load();
    http.expectOne('/api/workspace').flush({ detail: 'locked' }, { status: 500, statusText: 'Server Error' });
    expect(service.saveState()).toEqual({ kind: 'unavailable', message: 'locked' });
    expect(service.pages().length).toBe(SCREENS.length);

    service.renamePage('stack', 'One');
    vi.advanceTimersByTime(SAVE_DELAY_MS * 3);
    http.expectNone((r) => r.method === 'PUT');
  });

  describe('when the page goes away (#891)', () => {
    afterEach(() => vi.restoreAllMocks());

    function hide(state: DocumentVisibilityState): void {
      vi.spyOn(document, 'visibilityState', 'get').mockReturnValue(state);
      document.dispatchEvent(new Event('visibilitychange'));
    }

    /** True when the browser would ask before leaving. */
    function leaveIsQuestioned(): boolean {
      TestBed.tick();
      const event = new Event('beforeunload', { cancelable: true });
      window.dispatchEvent(event);
      return event.defaultPrevented;
    }

    it('sends a pending save at once on pagehide, as a request that outlives the page', () => {
      load();
      service.renamePage('stack', 'One');

      window.dispatchEvent(new Event('pagehide'));

      const req = expectSave('"e1"');
      expect(req.request.keepalive).toBe(true);
      expect((req.request.body as Workspace).pages[0].title).toBe('One');
      req.flush(null, { headers: { ETag: '"e2"' } });
      vi.advanceTimersByTime(SAVE_DELAY_MS * 2);
      http.expectNone((r) => r.method === 'PUT');
    });

    it('sends a pending save at once when the tab is hidden, and not while it is visible', () => {
      load();
      service.renamePage('stack', 'One');

      hide('visible');
      http.expectNone((r) => r.method === 'PUT');
      hide('hidden');

      expectSave('"e1"').flush(null, { headers: { ETag: '"e2"' } });
    });

    it('lets every save outlive the page, since one already on its way is not sent again', () => {
      load();
      service.renamePage('stack', 'One');
      vi.advanceTimersByTime(SAVE_DELAY_MS);
      const req = expectSave('"e1"');
      expect(req.request.keepalive).toBe(true);

      window.dispatchEvent(new Event('pagehide'));

      http.expectNone((r) => r.method === 'PUT');
      req.flush(null, { headers: { ETag: '"e2"' } });
    });

    it('sends a document past the keepalive limit as a plain request, counted in bytes', () => {
      load();
      // Two bytes a letter in UTF-8: under the limit by characters, over it by bytes.
      service.renamePage('stack', 'я'.repeat(KEEPALIVE_MAX_BYTES / 2));

      window.dispatchEvent(new Event('pagehide'));

      const req = expectSave('"e1"');
      expect(req.request.keepalive).toBe(false);
      req.flush(null, { headers: { ETag: '"e2"' } });
    });

    it('sends what is committed even while a drag is said to be in progress', () => {
      load();
      service.renamePage('stack', 'One');
      service.setDragging(true);
      vi.advanceTimersByTime(SAVE_DELAY_MS);

      window.dispatchEvent(new Event('pagehide'));

      expectSave('"e1"').flush(null, { headers: { ETag: '"e2"' } });
    });

    it('sends at once an edit that waited behind a save the hidden tab had on its way', () => {
      load();
      service.renamePage('stack', 'One');
      vi.advanceTimersByTime(SAVE_DELAY_MS);
      const first = expectSave('"e1"');
      service.renamePage('stack', 'Two');
      hide('hidden');
      http.expectNone((r) => r.method === 'PUT');

      first.flush(null, { headers: { ETag: '"e2"' } });
      vi.advanceTimersByTime(0);

      expectSave('"e2"').flush(null, { headers: { ETag: '"e3"' } });
    });

    it('sends nothing when there is nothing pending', () => {
      load();
      window.dispatchEvent(new Event('pagehide'));
      hide('hidden');
      http.expectNone((r) => r.method === 'PUT');
    });

    it('asks before leaving while the host does not hold a change, and not once it does', () => {
      load();
      expect(leaveIsQuestioned()).toBe(false);

      service.renamePage('stack', 'One');
      expect(leaveIsQuestioned()).toBe(true);
      vi.advanceTimersByTime(SAVE_DELAY_MS);
      expect(leaveIsQuestioned()).toBe(true);
      expectSave('"e1"').flush({ detail: 'disk full' }, { status: 500, statusText: 'Server Error' });
      expect(leaveIsQuestioned()).toBe(true);

      service.retry();
      vi.advanceTimersByTime(0);
      expectSave('"e1"').flush(null, { headers: { ETag: '"e2"' } });
      expect(leaveIsQuestioned()).toBe(false);
    });

    // #909: a reload can follow an edit before change detection has run, so the question cannot wait for an effect.
    it('asks before leaving from the moment of an edit, with no change detection in between', () => {
      load();
      TestBed.tick();

      service.renamePage('stack', 'One');

      const event = new Event('beforeunload', { cancelable: true });
      window.dispatchEvent(event);
      expect(event.defaultPrevented).toBe(true);
    });

    it('stops asking after an edit that an import replaced with no change detection in between', () => {
      load();
      TestBed.tick();

      service.renamePage('stack', 'One');
      // No timer runs between the edit and the answer, so change detection sees only the state they end in.
      service.importWorkspace(defaultWorkspace()).subscribe();
      http.expectOne('/api/workspace/import').flush(defaultWorkspace(), { headers: { ETag: '"i1"' } });

      expect(leaveIsQuestioned()).toBe(false);
    });

    it('asks before leaving a conflict, whose change is only this tab’s, and not when nothing can be saved', () => {
      load();
      service.renamePage('stack', 'Mine');
      vi.advanceTimersByTime(SAVE_DELAY_MS);
      expectSave('"e1"').flush(defaultWorkspace(), {
        status: 412,
        statusText: 'Precondition Failed',
        headers: { ETag: '"e9"' },
      });
      expect(leaveIsQuestioned()).toBe(true);

      service.saveState.set({ kind: 'unavailable', message: 'locked' });
      expect(leaveIsQuestioned()).toBe(false);
      service.saveState.set({ kind: 'newer', message: 'version 3' });
      expect(leaveIsQuestioned()).toBe(false);
    });
  });

  it('sends nothing over a workspace a newer console wrote, and says where that file is', () => {
    // Widget-workspace §6.3: the host answers 409 and leaves the file; this console shows the defaults and writes nothing.
    const detail =
      'C:\\data\\workspace.json was written by a newer console (workspace version 3; this one reads up to 2).';
    service.load();
    http.expectOne('/api/workspace').flush({ detail }, { status: 409, statusText: 'Conflict' });
    expect(service.saveState()).toEqual({ kind: 'newer', message: detail });
    expect(service.pages().length).toBe(SCREENS.length);

    service.renamePage('stack', 'One');
    vi.advanceTimersByTime(SAVE_DELAY_MS * 3);
    http.expectNone((r) => r.method === 'PUT');
  });

  it('says where a workspace the host could not use was moved, until dismissed', () => {
    service.load();
    http.expectOne('/api/workspace').flush(defaultWorkspace(), {
      headers: { ETag: '"e1"', 'Workspace-Kept-Aside': encodeURIComponent('C:\\данные\\workspace.unreadable-1.json') },
    });
    expect(service.keptAside()).toBe('C:\\данные\\workspace.unreadable-1.json');

    service.dismissKeptAside();
    expect(service.keptAside()).toBeNull();
  });

  it('opening a page is not an edit', () => {
    load();
    service.open('logs');
    vi.advanceTimersByTime(SAVE_DELAY_MS * 3);
    http.expectNone((r) => r.method === 'PUT');
    expect(service.workspace().activePageId).toBe('logs');
  });

  describe('pages', () => {
    beforeEach(() => load());
    afterEach(() => {
      vi.advanceTimersByTime(SAVE_DELAY_MS);
      for (const req of http.match((r) => r.method === 'PUT')) req.flush(null, { headers: { ETag: '"x"' } });
    });

    it('adds an empty page of the operator’s own', () => {
      const id = service.addPage();
      expect(service.pages().at(-1)).toEqual({ id, title: 'New page', builtIn: null, hidden: false, widgets: [] });
      expect(service.pageLink(id)).toEqual(['/page', id]);
      expect(service.pageLink('trace')).toEqual(['/', 'trace']);
    });

    it('opens a built-in page a newer console added by its id, since no route here knows its screen', () => {
      const newer = defaultWorkspace();
      newer.pages.push({ id: 'graphs', title: 'Graphs', builtIn: 'graphs', hidden: false, widgets: null });
      service.workspace.set(newer);
      expect(service.pageLink('graphs')).toEqual(['/page', 'graphs']);
    });

    it('renames, ignoring a blank title', () => {
      service.renamePage('logs', '  Tail  ');
      service.renamePage('logs', '   ');
      expect(service.pages()[1].title).toBe('Tail');
    });

    it('moves a page among the visible ones and to a named place', () => {
      service.movePageBy('stack', 1);
      expect(
        service
          .pages()
          .slice(0, 2)
          .map((p) => p.id),
      ).toEqual(['logs', 'stack']);
      service.setHidden('stack', true);
      service.movePageBy('logs', 1);
      expect(
        service
          .visiblePages()
          .slice(0, 2)
          .map((p) => p.id),
      ).toEqual(['broker', 'logs']);
      service.movePage('transcript', 'broker');
      expect(service.visiblePages()[0].id).toBe('transcript');
    });

    it('hides a built-in page rather than deleting it, and deletes the operator’s', () => {
      service.deletePage('mail');
      expect(service.hiddenPages().map((p) => p.id)).toEqual(['mail']);
      const id = service.addPage();
      service.deletePage(id);
      expect(service.pages().some((p) => p.id === id)).toBe(false);
    });

    it('puts a deleted page back where it stood', () => {
      const id = service.addPage();
      service.movePage(id, 'logs');
      const page = service.pages()[1];
      service.deletePage(id);
      service.restorePage(page, 1);
      expect(service.pages()[1]).toEqual(page);
    });

    it('duplicates a built-in page as the operator’s own, every widget with a new id', () => {
      const id = service.duplicatePage('runbooks');
      const copy = service.pages().find((p) => p.id === id);
      expect(copy?.title).toBe('Runbooks (copy)');
      expect(copy?.builtIn).toBeNull();
      const [widget] = copy?.widgets ?? [];
      expect(widget.type).toBe('runbooks');
      expect(widget.config).toEqual({ runbook: null });
      expect(widget.id).not.toBe(builtInWidgets('runbooks')[0].id);
    });

    it('resets a built-in page to its shipped widgets and title', () => {
      service.renamePage('logs', 'Tail');
      service.setWidgets('logs', []);
      service.resetPage('logs');
      expect(service.pages()[1]).toEqual({ id: 'logs', title: 'Logs', builtIn: 'logs', hidden: false, widgets: null });
    });

    it('starts the widgets of a reset page afresh, its defaults and the ones the operator added alike', () => {
      service.addWidget('stack', { type: 'reachability', cols: 24, rows: 3, config: { surfaces: [] } });
      const [shipped, added] = [builtInWidgets('stack')[0], (service.pages()[0].widgets ?? []).at(-1)!];
      const sessions = TestBed.inject(WidgetSessionStore);
      sessions.state(shipped.id, 'filter', '').set('kept');
      sessions.state(added.id, 'filter', '').set('kept');

      service.resetPage('stack');

      expect(sessions.state(shipped.id, 'filter', '')()).toBe('');
      expect(sessions.state(added.id, 'filter', '')()).toBe('');
    });

    it('adds a widget below the others and removes it, with what it kept for the session', () => {
      service.addWidget('logs', { type: 'alerts', cols: 6, rows: 4, config: { firingOnly: false } });
      const widgets = service.pages()[1].widgets ?? [];
      expect(widgets.length).toBe(2);
      expect(widgets[1]).toMatchObject({ x: 0, y: builtInWidgets('logs')[0].rows, cols: 6, rows: 4 });
      const sessions = TestBed.inject(WidgetSessionStore);
      sessions.state(widgets[1].id, 'filter', '').set('typed');

      service.removeWidget('logs', widgets[1].id);

      expect(service.pages()[1].widgets?.length).toBe(1);
      expect(sessions.state(widgets[1].id, 'filter', '')()).toBe('');
    });

    it('gives a widget another config and leaves its neighbours alone', () => {
      load();
      service.configureWidget('runbooks', 'builtin-runbooks-runbooks', { runbook: 'error-queue' });
      const [widget] = service.pages().find((p) => p.id === 'runbooks')?.widgets ?? [];
      expect(widget.config).toEqual({ runbook: 'error-queue' });
      expect(widget.id).toBe('builtin-runbooks-runbooks');
      vi.advanceTimersByTime(SAVE_DELAY_MS);
      expectSave('"e1"').flush(null, { headers: { ETag: '"e2"' } });
    });

    it('replaces the workspace by an import, and ignores a save that was already on its way', () => {
      load();
      service.renamePage('stack', 'Mine');
      vi.advanceTimersByTime(SAVE_DELAY_MS);
      const inFlight = expectSave('"e1"');

      const imported: Workspace = { ...defaultWorkspace(), pages: defaultWorkspace().pages.slice(0, 2) };
      let done = false;
      service.importWorkspace(imported).subscribe(() => (done = true));
      const req = http.expectOne('/api/workspace/import');
      expect(req.request.method).toBe('POST');
      expect(req.request.body).toEqual(imported);
      req.flush(imported, { headers: { ETag: '"i1"' } });
      expect(done).toBe(true);
      expect(
        service
          .pages()
          .slice(0, 2)
          .map((p) => p.title),
      ).toEqual(imported.pages.map((p) => p.title));
      expect(service.saveState().kind).toBe('saved');

      // The old save returns after the import: it must not take the import's etag from it.
      inFlight.flush(null, { headers: { ETag: '"e2"' } });
      service.renamePage('stack', 'After');
      vi.advanceTimersByTime(SAVE_DELAY_MS);
      expectSave('"i1"').flush(null, { headers: { ETag: '"i2"' } });
    });

    it('saves an edit made between an import and the return of the save it left behind', () => {
      load();
      service.renamePage('stack', 'Mine');
      vi.advanceTimersByTime(SAVE_DELAY_MS);
      const inFlight = expectSave('"e1"');
      service.importWorkspace(defaultWorkspace()).subscribe();
      http.expectOne('/api/workspace/import').flush(defaultWorkspace(), { headers: { ETag: '"i1"' } });

      service.renamePage('stack', 'After');
      vi.advanceTimersByTime(SAVE_DELAY_MS);
      http.expectNone((r) => r.method === 'PUT');
      expect(service.saveState().kind).toBe('pending');

      inFlight.flush(null, { headers: { ETag: '"e2"' } });
      vi.advanceTimersByTime(0);
      expectSave('"i1"').flush(null, { headers: { ETag: '"i2"' } });
      expect(service.saveState().kind).toBe('saved');
    });

    it('leaves the workspace as it was when the host refuses an import', () => {
      load();
      let refusal: unknown;
      service.importWorkspace({ nope: true }).subscribe({ error: (e: unknown) => (refusal = e) });
      http.expectOne('/api/workspace/import').flush({ detail: 'no pages' }, { status: 400, statusText: 'Bad Request' });
      expect(refusal).toBeTruthy();
      expect(service.pages().length).toBe(SCREENS.length);
      expect(service.saveState().kind).toBe('saved');
    });

    it('refuses a widget that would end below the last row the grid shows', () => {
      const tall = { type: 'alerts', cols: 24, rows: 100, config: { firingOnly: false } };
      const id = service.addPage();
      for (let i = 0; i < PAGE_ROWS / 100; i++) expect(service.addWidget(id, tall)).toBe(true);
      expect(service.addWidget(id, { ...tall, rows: 1 })).toBe(false);
      expect(service.pages().find((p) => p.id === id)?.widgets?.length).toBe(PAGE_ROWS / 100);
    });
  });
});
