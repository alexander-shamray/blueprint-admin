import { Page, expect } from '@playwright/test';

/** Whether the host holds the built-in page `id` as shipped: saved with no widgets of its own. */
async function asShipped(page: Page, id: string): Promise<boolean> {
  const saved = (await (await page.request.get('/api/workspace')).json()) as {
    pages: { id: string; widgets: unknown[] | null }[];
  };
  return saved.pages.find((p) => p.id === id)?.widgets === null;
}

/**
 * Puts a built-in page back as shipped once any save in flight has landed. The fake host keeps one workspace for the
 * whole run, so a test that configures a built-in page calls this after itself, pass or fail: a later test, or its own
 * retry, reads the same page.
 */
export async function resetPage(page: Page, id: string): Promise<void> {
  await expect(page.locator('.save-state')).toHaveCount(0, { timeout: 10_000 });
  // Asked of the host, not of the page: the test may have ended on any page, or before one was shown.
  if (await asShipped(page, id)) return;

  await page.goto(`/${id}`);
  await page.getByRole('button', { name: 'Page actions' }).click();
  await page.getByRole('menuitem', { name: 'Reset page' }).click();
  await expect.poll(() => asShipped(page, id), { timeout: 10_000 }).toBe(true);
}
