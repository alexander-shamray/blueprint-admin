import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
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
});
