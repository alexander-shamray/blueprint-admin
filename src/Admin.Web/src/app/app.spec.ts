import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { clearTranslations, loadTranslations } from '@angular/localize';
import { App } from './app';
import { AssistantService } from './assistant/assistant-service';
import { firstRender } from './first-render-testing';
import { SCREENS } from './screens';
import { defaultWorkspace } from './workspace/built-in-pages';
import { WorkspaceService } from './workspace/workspace-service';

await firstRender(() => {
  TestBed.configureTestingModule({
    imports: [App],
    providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
  });
  TestBed.createComponent(App).detectChanges();
});

describe('App', () => {
  it('shows the backend directory from the host config', async () => {
    TestBed.configureTestingModule({
      imports: [App],
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    const fixture = TestBed.createComponent(App);
    fixture.detectChanges();

    TestBed.inject(HttpTestingController)
      .expectOne('/api/config')
      .flush({
        backendDir: 'C:/dev/blueprint-backend',
        frontendDir: '',
        composeFile: '',
        fakePlatform: true,
        urls: {
          gateway: '',
          catalog: '',
          ordering: '',
          bff: '',
          inventory: '',
          payments: '',
          paymentSimulator: '',
          carrierSimulator: '',
          keycloak: '',
          grafana: '',
          client: '',
        },
      });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('C:/dev/blueprint-backend');
    expect(fixture.nativeElement.textContent).toContain('(fake platform)');
  });

  it('puts the title box back to the title the page has when a rename is blank, and trims one it keeps', () => {
    TestBed.configureTestingModule({
      imports: [App],
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    const fixture = TestBed.createComponent(App);
    fixture.detectChanges();
    TestBed.inject(HttpTestingController)
      .expectOne('/api/workspace')
      .flush(defaultWorkspace(), { headers: { ETag: '"e1"' } });
    const workspace = TestBed.inject(WorkspaceService);
    workspace.currentPageId.set('logs');
    workspace.editing.set(true);
    fixture.detectChanges();
    const box: HTMLInputElement = fixture.nativeElement.querySelector('input.page-title');
    const title = workspace.currentPage()!.title;
    const rename = (to: string): void => {
      box.value = to;
      box.dispatchEvent(new Event('change'));
      fixture.detectChanges();
    };

    rename('  ');
    expect(box.value).toBe(title);
    expect(workspace.currentPage()?.title).toBe(title);

    rename(' Mine ');
    expect(box.value).toBe('Mine');
    rename(' Mine  ');
    expect(box.value).toBe('Mine');
  });

  // Adopter manifest design §7: a refused manifest is one notice naming the path and linking the read.
  it.each([
    { state: 'refused', path: 'C:/stack/console-manifest.json', notice: true },
    { state: 'loaded', path: 'C:/stack/console-manifest.json', notice: false },
    { state: 'absent', path: null, notice: false },
  ])('shows a notice for the manifest only when it is $state and refused', async ({ state, path, notice }) => {
    TestBed.configureTestingModule({
      imports: [App],
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    const fixture = TestBed.createComponent(App);
    fixture.detectChanges();

    TestBed.inject(HttpTestingController)
      .expectOne('/api/manifest')
      .flush({
        state,
        path,
        counts: { services: 0, queues: 0, routes: 0, spans: 0, processes: 0, scenarios: 0 },
        errors: state === 'refused' ? ['services[0].url is not loopback.'] : [],
        processes: [],
        name: null,
        owner: null,
        scenarios: [],
      });
    await fixture.whenStable();
    fixture.detectChanges();

    const shown: HTMLElement | null = fixture.nativeElement.querySelector('.manifest-refused');
    expect(shown !== null).toBe(notice);
    if (shown) {
      expect(shown.textContent).toContain('C:/stack/console-manifest.json');
      expect(shown.querySelector('a')?.getAttribute('href')).toBe('/api/manifest');
    }
  });

  // Adopter manifest design §7: a loaded manifest with a refused scenario is one notice naming each such scenario.
  it('names each scenario a loaded manifest cannot run in one notice, and is quiet when every one can', async () => {
    TestBed.configureTestingModule({
      imports: [App],
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    const fixture = TestBed.createComponent(App);
    fixture.detectChanges();
    const scenario = (name: string, errors: string[]) => ({
      name,
      title: name,
      intro: null,
      owner: null,
      steps: null,
      errors,
    });

    TestBed.inject(HttpTestingController)
      .expectOne('/api/manifest')
      .flush({
        state: 'loaded',
        path: 'C:/stack/console-manifest.json',
        counts: { services: 0, queues: 0, routes: 0, spans: 0, processes: 0, scenarios: 3 },
        errors: [],
        processes: [],
        name: 'acme-shop',
        owner: null,
        scenarios: [scenario('lag', ['bad']), scenario('fine', []), scenario('loop', ['bad'])],
      });
    await fixture.whenStable();
    fixture.detectChanges();

    const shown: HTMLElement | null = fixture.nativeElement.querySelector('.manifest-scenarios-refused');
    expect(shown?.textContent).toContain('cannot be run: lag, loop.');
    expect(fixture.nativeElement.querySelector('.manifest-refused')).toBeNull();
  });

  it('still renders the shell when the initial config request fails', async () => {
    TestBed.configureTestingModule({
      imports: [App],
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    const fixture = TestBed.createComponent(App);
    fixture.detectChanges();

    TestBed.inject(HttpTestingController)
      .expectOne('/api/config')
      .flush('offline', { status: 0, statusText: 'Unknown Error' });
    await fixture.whenStable();
    fixture.detectChanges();

    const nav = fixture.nativeElement.querySelectorAll('nav a');
    expect(nav.length).toBe(SCREENS.length);
    expect(fixture.nativeElement.querySelector('router-outlet')).toBeTruthy();
    expect(fixture.nativeElement.querySelector('.hint')).toBeFalsy();
  });

  // #1058: the answer replaces the document, and an edit made before it with it.
  it.each([
    { read: 'answered', flush: (r: TestRequest) => r.flush(defaultWorkspace(), { headers: { ETag: '"e1"' } }) },
    { read: 'refused', flush: (r: TestRequest) => r.flush(null, { status: 500, statusText: 'Server Error' }) },
  ])('offers what edits the workspace only once the read of the saved one is $read', ({ flush }) => {
    TestBed.configureTestingModule({
      imports: [App],
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    const fixture = TestBed.createComponent(App);
    const element = fixture.nativeElement as HTMLElement;
    TestBed.inject(WorkspaceService).open('stack');
    TestBed.inject(AssistantService).status.set({ enabled: true, provider: 'fake', model: 'scripted', reason: null });
    fixture.detectChanges();
    const newPage = element.querySelector<HTMLButtonElement>('.new-page')!;

    expect(newPage.disabled).toBe(true);
    expect(element.querySelector('.edit-layout')).toBeNull();
    expect(element.querySelector('[aria-label="Page actions"]')).toBeNull();
    expect(element.querySelector('app-assistant-panel')).toBeNull();

    flush(TestBed.inject(HttpTestingController).expectOne('/api/workspace'));
    fixture.detectChanges();

    expect(newPage.disabled).toBe(false);
    expect(element.querySelector('.edit-layout')).not.toBeNull();
    expect(element.querySelector('[aria-label="Page actions"]')).not.toBeNull();
    expect(element.querySelector('app-assistant-panel')).not.toBeNull();
  });

  it('offers the Assistant widget type in the picker only while the assistant is on (AI assistant design §9.1)', () => {
    TestBed.configureTestingModule({
      imports: [App],
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    const fixture = TestBed.createComponent(App);
    const assistant = TestBed.inject(AssistantService);
    const types = (): string[] => fixture.componentInstance.widgetTypes().map((w) => w.type);

    assistant.status.set({ enabled: false, provider: null, model: null, reason: 'off' });
    expect(types()).not.toContain('assistant');
    expect(types()).toContain('note');

    assistant.status.set({ enabled: true, provider: 'fake', model: 'scripted', reason: null });
    expect(types()).toContain('assistant');
  });

  it('reads in the language whose translations loaded before it rendered', () => {
    // The id `ng extract-i18n` gives the side navigation's label (src/locale/messages.ru-RU.json).
    loadTranslations({ '3817498941817715969': 'Страницы' });
    try {
      TestBed.configureTestingModule({
        imports: [App],
        providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
      });
      const fixture = TestBed.createComponent(App);
      fixture.detectChanges();

      expect(fixture.nativeElement.querySelector('nav').getAttribute('aria-label')).toBe('Страницы');
    } finally {
      clearTranslations();
    }
  });

  it('holds the language switch while a layout change waits to be saved, since the switch reloads', () => {
    TestBed.configureTestingModule({
      imports: [App],
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    const app = TestBed.createComponent(App).componentInstance;

    expect(app.canSwitchLanguage()).toBe(true);
    for (const kind of ['pending', 'saving'] as const) {
      app.workspace.saveState.set({ kind });
      expect(app.canSwitchLanguage()).toBe(false);
    }
    app.workspace.saveState.set({ kind: 'failed', message: 'offline' });
    expect(app.canSwitchLanguage()).toBe(false);
    app.workspace.saveState.set({ kind: 'unavailable', message: 'offline' });
    expect(app.canSwitchLanguage()).toBe(true);
    // Nothing is sent over a newer console's file, so a reload loses no edit.
    app.workspace.saveState.set({ kind: 'newer', message: 'version 3' });
    expect(app.canSwitchLanguage()).toBe(true);
  });
});
