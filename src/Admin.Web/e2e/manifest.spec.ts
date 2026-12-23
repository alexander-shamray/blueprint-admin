import { expect, test } from './fixtures';
import { MANIFEST_URL } from './hosts';
import { answerProxiedGet } from './proxy-answer';

// The fakes with the invented adopter's manifest (adopter manifest design §11): its service is on the Stack screen,
// its ps row named and its readiness probed, and on the platform map with its route and queue, and its queue's consumer
// is on the Broker screen, with no recording behind any of it (§8).
test.use({ baseURL: MANIFEST_URL });

test('a loaded manifest is not refused, and its service is on the Stack screen, the platform map and the broker', async ({
  page,
}) => {
  const manifest = page.waitForResponse((r) => new URL(r.url()).pathname === '/api/manifest');
  await page.goto('/stack');
  expect(await (await manifest).json()).toMatchObject({
    state: 'loaded',
    counts: { services: 1, queues: 1, routes: 1, spans: 1, processes: 2, scenarios: 2 },
    errors: [],
  });
  await expect(page.locator('.manifest-refused')).toHaveCount(0);
  // Its one refused scenario is named in a notice of its own (§7), and costs the manifest nothing.
  await expect(page.locator('.manifest-scenarios-refused')).toContainText('cannot be run: points-unrestored.');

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
  await answerProxiedGet(page, /\/api\/v1\/loyalty\/orders\/([0-9a-f-]{36})\/award$/, (award) => ({
    process: 'points-award',
    id: award[1],
    state: 'AwaitingLedger',
    since: null,
    waitsFor: ['ledger.posted'],
  }));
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
  await expect(page.locator('ol.steps li.step .state', { hasText: '[ok]' })).toHaveCount(10, { timeout: 20_000 });
});

// A manifest scenario (adopter manifest design §6.2, §11), run against the fakes as a platform script is: listed after the
// platform's scripts and marked with the manifest's name, its cause confirmed before Run, its cause and restore answered
// by `RunbookRecordings`, its process wait by a route, as the strip's states are, since the fakes invent none (§8).
test('the Scenario screen runs a fixture scenario, with its cause confirmed, its strip and its export', async ({
  page,
}) => {
  await answerProxiedGet(page, /\/api\/v1\/loyalty\/orders\/([0-9a-f-]{36})\/award$/, (award) => ({
    process: 'points-award',
    id: award[1],
    state: 'Awarded',
    since: null,
    waitsFor: [],
  }));
  await page.goto('/scenario');

  const picker = page.getByRole('combobox', { name: 'Script' });
  const options = picker.locator('option');
  await expect(options.last()).toHaveText('Points with a cause never restored (from the manifest acme-shop)');
  await expect(options.last()).toBeDisabled();
  await expect(page.locator('details.refused-scenarios')).toContainText('has no restore of it after the cause');
  await picker.selectOption({ label: 'Points awarded while the outbox lags (from the manifest acme-shop)' });

  await expect(page.locator('.adopter-note')).toContainText("an invented adopter's docs/flows/points-award.md");
  const steps = page.locator('ol.steps li.step .title');
  await expect(steps).toHaveText(['Cause: lag', 'Call: publish', 'Call: place', 'Wait: awarded', 'Restore: unlag']);
  const run = page.getByRole('button', { name: 'Run' });
  await expect(page.locator('.cause-note li.cause')).toContainText('outbox-growth: OutboxGrowth (outage)');
  await expect(run).toBeDisabled();
  await page.getByRole('checkbox', { name: 'Confirm: cause OutboxGrowth (outage)' }).check();
  await expect(run).toBeEnabled();
  await run.click();

  const ok = page.locator('ol.steps li.step .state', { hasText: '[ok]' });
  await expect(ok).toHaveCount(5, { timeout: 60_000 });
  await expect(page.locator('ol.steps li.step').nth(2)).toContainText('scenario-');
  await expect(page.locator('ol.steps li.step').nth(3)).toContainText('points-award is Awarded.');
  // The strip, once the scenario saved its order: the BFF's read beside each process's (§6.2).
  const strip = page.locator('aside.saga');
  await expect(strip.locator('table.processes tbody tr')).toHaveCount(2);

  const exportButton = page.getByRole('button', { name: 'Export Markdown' });
  await expect(exportButton).toBeEnabled();
  const [download] = await Promise.all([page.waitForEvent('download'), exportButton.click()]);
  const chunks: Buffer[] = [];
  for await (const chunk of await download.createReadStream()) chunks.push(chunk as Buffer);
  const md = Buffer.concat(chunks).toString('utf-8');
  expect(md).toContain(': Points awarded while the outbox lags (from the manifest acme-shop)');
  expect(md).toContain("- Steps: the adopter's, from the service manifest");
  expect(md).toContain('Wait: awarded');
  expect(md).toContain('`scenario-');
  expect(md).toContain('this script has no `mail` step');

  await page.goto('/transcript');
  await expect(page.locator('body')).toContainText('outbox-growth');
});
