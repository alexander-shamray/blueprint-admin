import { TestBed } from '@angular/core/testing';
import { vi } from 'vitest';

/**
 * Renders a spec file's component once while the file is collected, where no test's timeout runs. A first render is the
 * slow one: jsdom parses the component's stylesheets, and Angular and jsdom code runs for the first time.
 *
 * TestBed and the clock are put back even when the render throws: spec files share a worker, and so both of them.
 */
export async function firstRender(render: () => unknown): Promise<void> {
  try {
    await render();
  } finally {
    TestBed.resetTestingModule();
    vi.useRealTimers();
  }
}
