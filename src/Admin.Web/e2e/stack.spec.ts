import { expect, test } from './fixtures';

test('the stack screen lists the fake services and runs up', async ({ page }) => {
  await page.goto('/stack');

  await expect(page.locator('table.services tbody tr')).toHaveCount(39);
  // As recorded: SQL Server has a healthcheck and the carrier simulator has none, so ps gives it a state and no health.
  const service = (name: string) =>
    page
      .locator('table.services tbody tr')
      .filter({ has: page.locator('td:first-child', { hasText: new RegExp(`^${name}$`) }) });
  await expect(service('sql')).toContainText('healthy');
  await expect(service('carrier-simulator')).toContainText('running');
  await expect(service('carrier-simulator')).not.toContainText('healthy');
  await expect(page.locator('.reachability span.up')).toHaveCount(14);
  // The store and the edge are surfaces of their own: an Up that leaves the image store unprovisioned looks green otherwise.
  await expect(page.locator('.reachability span.up', { hasText: 'object-store' })).toHaveCount(1);
  await expect(page.locator('.reachability span.up', { hasText: 'image-edge' })).toHaveCount(1);
  // The one-shot that makes the bucket is shown like a migrator: exited, with its code.
  await expect(service('object-store-init')).toContainText('exited');

  // The job lands in the page's Job output widget, which follows the job the page started last.
  await page.getByRole('button', { name: 'Up' }).click();
  const widget = page.getByRole('article', { name: 'Job output' });
  const output = widget.locator('app-output-pane pre');
  await expect(output).toContainText('exited 0');
  await expect(page.locator('.job-outcome')).toHaveText(/^Up finished: exit 0 in /);

  // The fake Up pulls two images: a row each, and the layers' lines kept out of the log until asked for.
  const pulls = widget.getByRole('region', { name: 'Image pulls' });
  await expect(pulls.getByRole('rowheader')).toHaveText(['grafana/otel-lgtm:0.37.0', 'redis:7.4.11-alpine']);
  await expect(pulls.locator('.pull-summary')).toHaveText('Images pulled: 2 · 946 MB');
  // And the containers: a row each at its last verb, the fake Up's lines for them kept out of the log the same way.
  const containers = widget.getByRole('region', { name: 'Containers' });
  await expect(containers.getByRole('row', { name: /^commerce-gateway-1 healthy/ })).toBeVisible();
  await expect(containers.locator('.pull-summary')).toContainText('Containers settled: 5 of 5');
  await expect(output).not.toContainText('3c5e70de2899');
  await expect(output).not.toContainText('commerce-gateway-1  Healthy');
  await widget.getByRole('button', { name: /^Show the lines behind the tables/ }).click();
  await expect(output).toContainText('3c5e70de2899  Pull complete');
  await expect(output).toContainText('commerce-gateway-1  Healthy');

  // The pane fills the tile and scrolls its own log, so the tile's body never scrolls as well.
  const body = widget.locator('.ws-body');
  expect(await body.evaluate((el) => el.scrollHeight <= el.clientHeight)).toBe(true);
});

// FakeGrafana answers each dashboard query with its live recording of 2026-10-03.
test('the stack screen shows every recorded golden signal per service', async ({ page }) => {
  await page.goto('/stack');
  const rows = page.getByRole('region', { name: 'Golden signals' }).locator('table.signals tbody tr');

  await expect(rows).toHaveCount(8);
  // The held prices have no series per service, so they are a view of their own.
  const held = page.getByRole('region', { name: 'Held prices' });
  await expect(held.locator('table.price-holds tbody tr')).toHaveCount(3);
  await expect(held.locator('.price-answer')).toContainText('42 s');
  // The gateway answered 401s and 422s and no 5xx, which is a zero share, not a dash; it runs no commands.
  await expect(rows.filter({ hasText: 'Gateway.Api' }).locator('td')).toHaveText([
    'Gateway.Api',
    '0.22',
    '0.0 %',
    '523 ms',
    '0.032',
    '0.033',
    '—',
    '—',
  ]);
  // Payments served no HTTP in the window, so its share is undefined and its refusals are zeros.
  await expect(rows.filter({ hasText: 'Payments.Api' }).locator('td')).toHaveText([
    'Payments.Api',
    '0',
    '—',
    '29 ms',
    '0',
    '0',
    '4750 ms',
    '—',
  ]);
});

// FakeGrafana answers each outbox dashboard query from OutboxAnswers, which is written by hand.
test("the stack screen shows each service's outbox lanes, one no table of the console lists among them", async ({
  page,
}) => {
  await page.goto('/stack');
  const rows = page.getByRole('region', { name: 'Outbox' }).locator('table.outbox tbody tr');

  // Four services with two lanes each, and two with a lag and no outbox series, one row apiece.
  await expect(rows).toHaveCount(10);
  // An abandoned Broker row keeps its lane's age up; the service and its delivery lag sit once beside its lanes.
  await expect(rows.filter({ hasText: 'Inventory.Api' }).locator('td')).toHaveText([
    'Inventory.Api',
    'Broker',
    '30 min',
    '3',
    '1',
    '90 ms',
  ]);
  await expect(rows.filter({ hasText: 'Inventory.Api' }).locator('td.abandoned')).toHaveText('1');
  // Loyalty.Api is in no table of the console: it shows because the queries select by service_name.
  await expect(rows.filter({ hasText: 'Loyalty.Api' }).locator('td')).toHaveText([
    'Loyalty.Api',
    'Broker',
    '4.2 s',
    '1',
    '0',
    '310 ms',
  ]);
  // Payments.Api has no outbox series here, and its lag quantile is not a number: a dash, not a zero.
  await expect(rows.filter({ hasText: 'Payments.Api' }).locator('td')).toHaveText([
    'Payments.Api',
    '—',
    '—',
    '—',
    '—',
    '—',
  ]);
});

// FakeGrafana answers the rules read with a hand-shaped recording: one rule firing, one pending, the rest quiet.
// The waiting rules are the backend's awaiting-signal.yaml, which no Prometheus lists, so the host adds them.
test('the stack screen lists a firing, a pending and a quiet rule, and the waiting ones apart', async ({ page }) => {
  await page.goto('/stack');
  const alerts = page.getByRole('region', { name: 'Alerts' });
  const loaded = alerts.locator('table.alerts tbody tr');

  // The rules grafana-prometheus-rules.json lists.
  await expect(loaded).toHaveCount(9);
  await expect(loaded.first().locator('td')).toHaveText(['ErrorQueueDepth', 'firing', 'page', '1']);
  await expect(loaded.filter({ hasText: 'Latency' })).toHaveClass('state-pending');
  await expect(loaded.filter({ hasText: 'ErrorRateGateway' })).toHaveClass('state-inactive');

  const waiting = alerts.locator('table.waiting tbody tr');
  await expect(waiting).toHaveCount(2);
  await expect(waiting.filter({ hasText: 'OrdersAwaitingReview' }).locator('td')).toHaveText([
    'OrdersAwaitingReview',
    'ordering_order_reviews_oldest_age_seconds',
  ]);
  await expect(alerts.locator('table.alerts')).not.toContainText('OrdersAwaitingReview');
});

// FakePlatformScripts replays this workstation's answers to the doctor's reads, with the host RabbitMQ that
// held 5672 and 15672 kept in the listener recording (WorkstationRecordings.Listeners).
test('the workstation panel is read before Up, green where fine and red where a port is held', async ({ page }) => {
  await page.goto('/stack');
  const rows = page.getByRole('region', { name: 'Workstation' }).locator('table.doctor tbody tr');

  await expect(rows).toHaveCount(11);
  await expect(rows.filter({ hasText: 'Python' })).toHaveClass('state-Ok');
  // FrontendInstall.Replayed: FakePlatform has no frontend clone to read, so the row is the recorded "agrees" (#369).
  await expect(rows.filter({ hasText: 'Frontend install' })).toHaveClass('state-Ok');
  await expect(rows.filter({ has: page.getByRole('rowheader', { name: 'k6', exact: true }) })).toHaveClass('state-Ok');
  await expect(rows.filter({ hasText: 'Object store' })).toHaveClass('state-Ok');
  await expect(rows.filter({ hasText: 'Docker' })).toHaveClass('state-Ok');
  await expect(rows.filter({ hasText: 'Docker' }).locator('td.state')).toHaveText('ok');
  await expect(rows.filter({ hasText: 'Ports' })).toHaveClass('state-Problem');
  await expect(rows.filter({ hasText: 'Ports' }).locator('td.detail')).toHaveText(
    'Held by another program, so Up cannot publish them: 5672, 15672 by erl (pid 7376).',
  );
});

// #81's audit: the panel's heading is a heading, its table names its columns and rows, and the job output is a log
// a keyboard can reach that is not announced line by line, beside a status that says how the job ended.
test('the workstation panel and the job output read correctly to assistive technology', async ({ page }) => {
  await page.goto('/stack');
  const workstation = page.getByRole('region', { name: 'Workstation' });

  await expect(
    page
      .getByRole('article', { name: 'Workstation doctor' })
      .getByRole('heading', { name: 'Workstation doctor', level: 2 }),
  ).toBeVisible();
  await expect(workstation.getByRole('columnheader')).toHaveText(['Check', 'Verdict', 'What the reads said']);
  await expect(workstation.getByRole('rowheader', { name: 'Ports' })).toBeVisible();

  await page.getByRole('button', { name: 'Up' }).click();
  const log = page.getByRole('log', { name: 'Job output' });
  await expect(log).toHaveAttribute('aria-live', 'off');
  await expect(log).toContainText('exited 0');
  await expect(page.locator('app-output-pane').getByRole('status')).toHaveText('The job exited 0.');
});

test('wiping volumes needs the typed confirmation', async ({ page }) => {
  await page.goto('/stack');
  const wipe = page.getByRole('button', { name: 'Down and wipe' });

  await expect(wipe).toBeDisabled();
  await expect(page.getByPlaceholder('type: down -v')).toHaveAccessibleName('Type down -v to confirm wiping volumes');
  await page.getByPlaceholder('type: down -v').fill('down -v');
  await expect(wipe).toBeEnabled();

  await wipe.click();
  await expect(page.locator('app-output-pane pre')).toContainText('Volume commerce_sql-data  Removed');
});

test('reset needs the typed confirmation, then runs down -v, up and the readiness wait as one job', async ({
  page,
}) => {
  await page.goto('/stack');
  const reset = page.getByRole('button', { name: 'Reset' });

  await expect(reset).toBeDisabled();
  await page.getByPlaceholder('type: down -v').fill('down -v');
  await reset.click();

  const output = page.locator('app-output-pane pre');
  await expect(output).toContainText('Volume commerce_sql-data  Removed');
  await expect(
    page.getByRole('region', { name: 'Containers' }).getByRole('row', { name: /^commerce-gateway-1 healthy/ }),
  ).toBeVisible();
  await expect(output).toContainText(
    'ready: gateway, catalog, ordering, bff, inventory, payments, privacy, receipts, exchange, ' +
      'object-store, image-edge, keycloak, grafana',
  );
  await expect(output).toContainText('exited 0');
  // The readiness wait is a checklist of the surfaces, every one answering by the `ready:` line.
  await expect(page.getByRole('region', { name: 'Readiness' }).locator('.pull-summary')).toHaveText(
    /^Ready: (\d+) of \1 surfaces answer$/,
  );
  // Reset is three steps under one job; each reads done once the job has ended.
  await expect(page.locator('app-output-pane .steps li')).toHaveText([
    /^down -v done/,
    /^up -d --wait done/,
    /^readiness done/,
  ]);
});

// Last in the file: FakePlatformScripts replays each block of run-locally.md's load run as a live run printed it, and the
// run's block puts FakeGrafana's strip on the signals recorded 150 s into that run for a minute (LoadRunRecordings,
// FakeStack.LoadWindow), which the idle-strip test above would otherwise read. The test ends on a Down, which removes the
// container holding the samples (FakeStack.Unload), so a rerun on a reused host reads the idle strip as well; a run that
// fails before that Down sends one after it, since a timeout skips the rest of the test.
test.describe('the load run', () => {
  test.afterEach(async ({ request }, testInfo) => {
    if (testInfo.status !== testInfo.expectedStatus) {
      await request.post('/api/stack/backend/down', { data: { wipeVolumes: false } });
    }
  });

  test('a load run runs the backend SLO run as one job, the strip beside it reads the load, and a Down ends it', async ({
    page,
  }) => {
    test.setTimeout(45_000);
    await page.goto('/stack');
    const load = page.getByRole('region', { name: 'Load run' });

    await expect(load).toContainText('A local run is not a staging baseline and proves nothing about the SLO (§13.7).');
    await expect(load.getByRole('button', { name: 'Stop load' })).toBeDisabled();
    await load.getByRole('button', { name: 'Run load' }).click();

    const output = page.locator('app-output-pane pre');
    await expect(output).toContainText('token check: pass');
    await expect(output).toContainText('k6 exit: 0');
    await expect(output).toContainText('k6 exited 0: a pass');
    // The run's progress lines are a bar above the log; two scenarios, so no length is guessed.
    await expect(page.getByRole('region', { name: 'k6 run', exact: true }).locator('.pull-summary')).toHaveText(
      /^k6 · [\d:]+ · \d+ of 20 users · \d+ iterations complete, 0 interrupted$/,
    );
    await expect(load.locator('.load-run-status')).toHaveText(/exited 0/);

    // The strip reads on its own 15-second timer, so the load arrives at its next tick.
    const gateway = page
      .getByRole('region', { name: 'Golden signals' })
      .locator('table.signals tbody tr')
      .filter({ hasText: 'Gateway.Api' });
    await expect(gateway.locator('td').nth(1)).toHaveText('2.3', { timeout: 20_000 });

    await page.getByRole('button', { name: 'Down', exact: true }).click();
    await expect(output).toContainText('Network commerce_default  Removed');
    await page.reload();
    await expect(gateway.locator('td').nth(1)).toHaveText('0.22');
  });
});
