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
    counts: { services: 1, queues: 1, routes: 1, spans: 1, processes: 2 },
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

// The process strip (adopter manifest design §6.1, §11): each of the run's order reads reads each fixture process too.
// The fakes answer every process read 404, no instance kept (§8), and invent no state, so the award process's state is
// the route's, as the saga's disagreeing pair is; the refund process is left to the fakes.
test('the Scenario screen reads each fixture process by the run order, beside the saga', async ({ page }) => {
  await page.route('**/api/proxy', async (route) => {
    const sent = route.request().postDataJSON() as { method?: string; url?: string; correlationId?: string };
    const award = /\/api\/v1\/loyalty\/orders\/([0-9a-f-]{36})\/award$/.exec(sent.url ?? '');
    if (sent.method === 'GET' && award) {
      await route.fulfill({
        json: {
          outcome: 'responded',
          status: 200,
          headers: {},
          body: JSON.stringify({
            process: 'points-award',
            id: award[1],
            state: 'AwaitingLedger',
            since: null,
            waitsFor: ['ledger.posted'],
          }),
          bodyTruncated: false,
          bodyError: null,
          elapsedMs: 1,
          correlationId: sent.correlationId ?? null,
        },
      });
    } else {
      await route.continue();
    }
  });
  await page.goto('/scenario');
  await page.getByRole('button', { name: 'Run' }).click();

  const strip = page.locator('aside.saga');
  await expect(strip.locator('.saga-status')).toHaveText('delivered', { timeout: 20_000 });
  const rows = strip.locator('table.processes tbody tr');
  await expect(rows).toHaveCount(2);
  const award = rows.filter({ has: page.locator('.process-name', { hasText: /^points-award$/ }) });
  await expect(award.locator('.process-service')).toHaveText('(loyalty)');
  await expect(award.locator('.process-state')).toHaveText('AwaitingLedger');
  await expect(award.locator('.process-since')).toHaveText('unknown (the service does not say)');
  await expect(award.locator('.process-waits')).toHaveText('ledger.posted');
  const refund = rows.filter({ has: page.locator('.process-name', { hasText: /^points-refund$/ }) });
  await expect(refund.locator('.process-state')).toContainText('no instance kept');
  await expect(strip.locator('.processes-caveat')).toContainText('StuckProcess');
  // A process read belongs to no step: the run passes whatever the strip says.
  await expect(page.locator('ol.steps li.step .state', { hasText: '[ok]' })).toHaveCount(9, { timeout: 20_000 });
});
