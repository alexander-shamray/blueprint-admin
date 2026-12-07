import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { defaultWorkspace } from './built-in-pages';
import { WorkspacePage } from './workspace-page';
import { WorkspaceService } from './workspace-service';

describe('WorkspacePage', () => {
  beforeEach(() =>
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] }),
  );

  // #891: the grid goes with the page, so a gesture it had going never reports its end.
  it('ends any drag when it goes, so saving is not held off for good', () => {
    const fixture = TestBed.createComponent(WorkspacePage);
    const said = vi.spyOn(TestBed.inject(WorkspaceService), 'setDragging');

    fixture.destroy();

    expect(said).toHaveBeenCalledWith(false);
  });

  // #1058: the answer replaces the document, so an edit made on a page shown before it would be lost.
  it('shows no page, and opens none, until the saved workspace is read', async () => {
    TestBed.overrideProvider(ActivatedRoute, {
      useValue: { data: of({ builtIn: 'mail' }), paramMap: of(convertToParamMap({})) },
    });
    const workspace = TestBed.inject(WorkspaceService);
    const fixture = TestBed.createComponent(WorkspacePage);
    const element = fixture.nativeElement as HTMLElement;
    workspace.load();
    await fixture.whenStable();

    expect(element.querySelector('app-workspace-grid')).toBeNull();
    expect(element.textContent).not.toContain('There is no page here.');
    expect(workspace.currentPage()).toBeNull();

    const saved = defaultWorkspace();
    saved.pages = saved.pages.map((p) => (p.id === 'mail' ? { ...p, widgets: [] } : p));
    TestBed.inject(HttpTestingController)
      .expectOne('/api/workspace')
      .flush(saved, { headers: { ETag: '"e1"' } });
    await fixture.whenStable();

    expect(element.querySelector('app-workspace-grid')).not.toBeNull();
    expect(workspace.currentPage()?.id).toBe('mail');
  });
});
