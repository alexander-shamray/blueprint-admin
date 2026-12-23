import { expect, test } from './fixtures';
import { resetPage } from './reset-page';

// After each, whether it passed, failed or timed out: one switches the Permissions widget's auto-refresh on.
test.afterEach(async ({ page }) => {
  await resetPage(page, 'broker');
});

// The BFF projection panel against the fake platform's recordings of run-locally.md's lines: the repair finds every
// row already in the BFF's inbox, and the rebuild stops the BFF, replays the 24 events, starts it, and sees every queue empty.
test('the projection panel states its limits, then runs a repair and a confirmed rebuild', async ({ page }) => {
  await page.goto('/broker');
  const panel = page.getByRole('article', { name: 'BFF projection' });

  await expect(panel.locator('ul.limits li')).toHaveCount(4);
  await expect(panel.locator('ul.limits')).toContainText('A replay reaches back one outbox window and no further');
  for (const queue of ['bff-order-events', 'bff-packing-events', 'bff-amendment-events', 'bff-receipt-events']) {
    await expect(panel.locator('.depth')).toContainText(`[drained] ${queue} is empty.`);
  }

  await panel.getByRole('button', { name: 'Repair' }).click();
  const log = panel.getByRole('log', { name: 'Job output' });
  await expect(log).toContainText('Skipped 24 event(s) the BFF');
  await expect(log).toContainText(
    'bff-order-events, bff-packing-events, bff-amendment-events, bff-receipt-events: 0 messages (drained). Trust the projection now.',
  );
  await expect(log).toContainText('exited 0');
  await expect(log).not.toContainText('web-bff');

  const rebuild = panel.getByRole('button', { name: 'Rebuild' });
  await expect(rebuild).toBeDisabled();
  await panel.getByLabel('Type bff-replay --reset to confirm a rebuild').fill('bff-replay --reset');
  await expect(rebuild).toBeEnabled();
  await rebuild.click();

  await expect(log).toContainText(
    'Sent 24 event(s) to bff-order-events and bff-packing-events and bff-amendment-events and bff-receipt-events.',
  );
  await expect(log).toContainText('exited 0');
  const text = (await log.textContent()) ?? '';
  expect(text.indexOf('stop web-bff')).toBeGreaterThan(-1);
  expect(text.indexOf('Reset: the order rows')).toBeGreaterThan(text.indexOf('stop web-bff'));
  expect(text.indexOf('start web-bff')).toBeGreaterThan(text.indexOf('Reset: the order rows'));
});

// The dead-letter workbench against the fake tool (src/Admin.Host/Fakes/DeadLetterRecordings.cs): the error queue holds one
// faulted PriceChanged; each run sets the operator's password and clears it, and the real run needs the typed flag.
test('an error queue opens into its message, dry-runs a replay, then replays it with the typed confirmation', async ({
  page,
}) => {
  await page.goto('/broker');
  await page.getByRole('button', { name: 'Open the messages on ordering-catalog-events_error' }).click();

  const panel = page.getByRole('article', { name: 'Dead-letter workbench' });
  const message = panel.locator('article.dead-letter');
  await expect(message).toHaveCount(1);
  await expect(message).toContainText(
    'System.InvalidOperationException: Product 0199a3f0-4b1c-7d2e-9f10-2a3b4c5d6e7f has no row in the price projection',
  );
  await expect(message).toContainText('urn:message:Common.Contracts.Catalog.V1:PriceChanged');
  await expect(message.getByRole('link', { name: 'fake-corr-0002' })).toHaveAttribute('href', '/trace/fake-corr-0002');
  await expect(panel.getByRole('button', { name: 'Replay for real' })).toHaveCount(0);

  await message.getByRole('button', { name: 'Dry-run replay' }).click();
  const log = panel.getByRole('log', { name: 'Job output' });
  // The tool's per-message line is a row of the result table; the log keeps the tool's other lines.
  const results = panel.getByRole('region', { name: 'Messages' });
  await expect(results.locator('.move-summary')).toHaveText('1 would be replayed (dry run)');
  const row = results.locator('tbody tr');
  await expect(row).toHaveCount(1);
  await expect(row).toContainText('would be replayed');
  await expect(row).toContainText('ordering-catalog-events');
  await expect(log).not.toContainText('would-replay');
  await expect(log).toContainText('dry run: nothing left ordering-catalog-events_error');
  await expect(log).toContainText('clear_password dead-letter-operator');
  await expect(log).toContainText('exited 0');

  const execute = panel.getByRole('button', { name: 'Replay for real' });
  await expect(execute).toBeDisabled();
  await panel.getByLabel('Type --execute to replay for real').fill('--execute');
  await expect(execute).toBeEnabled();
  await execute.click();

  await expect(results.locator('.move-summary')).toHaveText('1 replayed');
  await expect(log).toContainText('--execute --record');
  await expect(log).toContainText('exited 0');
  await expect(log).not.toContainText('would-replay');
  // The lines the table is made of are one click away.
  await panel.getByRole('button', { name: /Show the lines behind the tables/ }).click();
  await expect(log).toContainText('replayed');
});

// Against the fake platform's recorded rabbitmqctl output (src/Admin.Host/Fakes/fixtures/rabbitmq-*.json):
// twenty-seven queues, an _error queue and a _skipped queue each holding a message, ordering-catalog-events empty; 84 exchanges;
// 162 bindings, among them run-locally.md's two for Catalog's price changes reaching Ordering; a permission row per
// service user.
test('the broker screen lists queues, exchanges, bindings and permissions', async ({ page }) => {
  await page.goto('/broker');

  await expect(page.locator('table.queues tbody tr')).toHaveCount(35);
  await expect(page.locator('table.queues tbody tr.error-queue')).toHaveCount(1);
  await expect(page.locator('table.queues tbody tr.error-queue')).toContainText(
    '[error] ordering-catalog-events_error',
  );
  await expect(page.locator('table.queues tbody tr.skipped-queue')).toHaveCount(1);
  await expect(page.locator('table.queues tbody tr.skipped-queue')).toContainText('[skipped] bff-order-events_skipped');
  await expect(page.locator('table.queues tbody tr.skipped-queue')).toContainText("the BFF's order projection");
  await expect(page.locator('table.queues tbody tr.skipped-queue a')).toHaveAttribute(
    'href',
    /\/docs\/runbooks\/skipped-queue\.md$/,
  );
  await expect(page.locator('table.queues tbody tr.error-queue a')).toHaveAttribute(
    'href',
    /\/docs\/runbooks\/error-queue\.md$/,
  );
  await expect(page.locator('app-drained-indicator')).toContainText('[drained] ordering-catalog-events');
  await expect(page.locator('table.exchanges tbody tr')).toHaveCount(93);
  await expect(page.locator('table.exchanges tbody tr', { hasText: 'ordering-fulfilment-saga_delay' })).toContainText(
    'x-delayed-message',
  );
  const bindings = page.locator('table.bindings tbody tr');
  await expect(bindings).toHaveCount(183);
  await expect(bindings.filter({ hasText: 'Common.Contracts.Catalog.V1:PriceChanged' })).toHaveText(
    /Common\.Contracts\.Catalog\.V1:PriceChanged\s+ordering-catalog-events\s+exchange/,
  );
  await expect(
    bindings.filter({ has: page.locator('td:first-child', { hasText: /^ordering-catalog-events$/ }) }),
  ).toHaveText(/ordering-catalog-events\s+ordering-catalog-events\s+queue/);
  await expect(page.locator('table.permissions tbody tr')).toHaveCount(11);

  await page.getByRole('article', { name: 'Queues' }).getByRole('button', { name: 'Refresh' }).click();
  await expect(page.locator('table.queues tbody tr')).toHaveCount(35);

  // Auto-refresh is each widget's own, off until switched on in its settings: here the Permissions widget's.
  const reread = page.waitForRequest('**/api/broker/permissions');
  await page.getByRole('button', { name: 'Edit layout' }).click();
  await page.getByRole('button', { name: 'Configure Permissions' }).click();
  await page.getByRole('menuitem', { name: 'Edit settings…' }).click();
  const settings = page.getByRole('form', { name: 'Settings of Permissions' });
  await settings.getByLabel('Refresh every 5 s').check();
  await settings.getByRole('button', { name: 'Apply' }).click();
  await reread;
});

// §4.2: nothing that unlocks a real run outlives the widget. A dry run armed the real run, and leaving the page and coming
// back finds the workbench closed, the gate empty, and the typed confirmation gone.
test('a page left and returned to finds the dead-letter gates empty', async ({ page }) => {
  await page.goto('/broker');
  await page.getByRole('button', { name: 'Open the messages on ordering-catalog-events_error' }).click();
  const panel = page.getByRole('article', { name: 'Dead-letter workbench' });
  await panel.getByRole('button', { name: 'Dry-run replay' }).click();
  await panel.getByLabel('Type --execute to replay for real').fill('--execute');
  await expect(panel.getByRole('button', { name: 'Replay for real' })).toBeEnabled();

  // The shell's link, not page.goto: a reload would empty everything and prove nothing.
  await page.getByRole('link', { name: 'Stack' }).click();
  await expect(page).toHaveURL(/\/stack$/);
  await page.getByRole('link', { name: 'Broker' }).click();
  await expect(page).toHaveURL(/\/broker$/);
  // The workbench is lazy-loaded: the absences below mean something only once it has rendered again, closed.
  await expect(panel.locator('section.dead-letters p.empty')).toBeVisible();

  await expect(panel.locator('article.dead-letter')).toHaveCount(0);
  await expect(panel.getByRole('button', { name: 'Replay for real' })).toHaveCount(0);
  await expect(panel.getByLabel('Type --execute to replay for real')).toHaveCount(0);
});
