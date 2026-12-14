import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { firstRender } from '../first-render-testing';
import { defaultWorkspace } from './built-in-pages';
import { WorkspacePage } from './workspace-page';
import { WorkspaceService } from './workspace-service';

describe('WorkspacePage', async () => {
  function configure(): void {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
  }

  beforeEach(configure);

  /** The built-in Mail page, its saved workspace asked for and not yet answered. */
  async function openMail() {
    TestBed.overrideProvider(ActivatedRoute, {
      useValue: { data: of({ builtIn: 'mail' }), paramMap: of(convertToParamMap({})) },
    });
    const workspace = TestBed.inject(WorkspaceService);
    const fixture = TestBed.createComponent(WorkspacePage);
    workspace.load();
    await fixture.whenStable();
    return { workspace, fixture, element: fixture.nativeElement as HTMLElement };
  }

  /** Answers the read with the Mail page saved empty, so the grid shows with no widget's lazy code to load. */
  async function answer(fixture: { whenStable: () => Promise<unknown> }): Promise<void> {
    const saved = defaultWorkspace();
    saved.pages = saved.pages.map((p) => (p.id === 'mail' ? { ...p, widgets: [] } : p));
    TestBed.inject(HttpTestingController)
      .expectOne('/api/workspace')
      .flush(saved, { headers: { ETag: '"e1"' } });
    await fixture.whenStable();
  }

  // The grid comes only with the answer, so the render goes that far: the second test is the first to show it.
  await firstRender(async () => {
    configure();
    const { fixture } = await openMail();
    await answer(fixture);
  });

  // #891: the grid goes with the page, so a gesture it had going never reports its end.
  it('ends any drag when it goes, so saving is not held off for good', () => {
    const fixture = TestBed.createComponent(WorkspacePage);
    const said = vi.spyOn(TestBed.inject(WorkspaceService), 'setDragging');

    fixture.destroy();

    expect(said).toHaveBeenCalledWith(false);
  });

  // #1058: the answer replaces the document, so an edit made on a page shown before it would be lost.
  it('shows no widget until the saved workspace is read, though its page is the open one', async () => {
    const { workspace, fixture, element } = await openMail();

    expect(element.querySelector('app-workspace-grid')).toBeNull();
    expect(element.textContent).not.toContain('There is no page here.');
    expect(workspace.currentPageId()).toBe('mail');

    await answer(fixture);

    expect(element.querySelector('app-workspace-grid')).not.toBeNull();
  });
});
