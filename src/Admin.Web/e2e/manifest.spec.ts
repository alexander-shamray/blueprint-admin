import { expect, test } from './fixtures';
import { MANIFEST_URL } from './hosts';

// The fakes with the invented adopter's manifest (adopter manifest design §11): its service is on the Stack screen,
// its ps row named and its readiness probed, and on the platform map with its route and queue, and its queue's consumer
// is on the Broker screen, with no recording behind any of it (§8).
test.use({ baseURL: MANIFEST_URL });

test('a loaded manifest is quiet, and its service is on the Stack screen, the platform map and the broker', async ({
  page,
}) => {
  const manifest = page.waitForResponse((r) => new URL(r.url()).pathname === '/api/manifest');
  await page.goto('/stack');
  expect(await (await manifest).json()).toMatchObject({
    state: 'loaded',
    counts: { services: 1, queues: 1, routes: 1, spans: 1 },
    errors: [],
  });
  await expect(page.locator('.manifest-refused')).toHaveCount(0);

  const row = page
    .locator('table.services tbody tr')
    .filter({ has: page.locator('td:first-child', { hasText: /^loyalty-api$/ }) });
  await expect(row.locator('td.named')).toHaveText('loyalty');
  await expect(row).toContainText('running');
  await expect(
    page
      .locator('table.services tbody tr')
      .filter({ has: page.locator('td:first-child', { hasText: /^catalog-api$/ }) })
      .locator('td.named'),
  ).toHaveText('catalog');
  await expect(page.locator('.reachability span.up', { hasText: 'loyalty' })).toHaveCount(1);

  await page.goto('/map');
  const loyalty = page.getByRole('region', { name: 'Service loyalty' });
  await expect(loyalty.locator('table.routes')).toContainText('ANY /api/v1/loyalty/');
  await expect(loyalty.locator('table.routes')).toContainText('loyalty:member');
  await expect(loyalty.locator('table.queues')).toContainText('loyalty-order-events');
  await expect(page.getByRole('region', { name: 'Service ordering' })).toBeVisible();
  await expect(page.locator('.disagreements li', { hasText: 'loyalty' })).toHaveCount(0);

  await page.goto('/broker');
  await expect(
    page
      .locator('table.queues tbody tr')
      .filter({ hasText: /^\s*loyalty-order-events\s/ })
      .locator('td.consumer'),
  ).toHaveText("Loyalty's points on paid orders");
});
