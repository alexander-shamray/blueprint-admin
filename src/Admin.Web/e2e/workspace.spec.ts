// First, because the screens below pull in the widget catalogue, which calls `$localize` when its module loads; the
// browser has it from the build's polyfills and this Node process does not.
import '@angular/localize/init';
import { readFile } from 'node:fs/promises';
import { Locator, Page, Request } from '@playwright/test';
import { expect, test } from './fixtures';
import { openPalette } from './palette';
import { resetPage } from './reset-page';
import { join } from 'node:path';
import { SCREENS } from '../src/app/screens';

// The widget workspace (#383, widget-workspace spec §11). Against the fake platform, whose workspace file lives in a
// temp directory, so a page made here never reaches a real one; the walk deletes its page at the end all the same,
// because every spec file shares one host.
// Every built-in page is built from widgets (#391 was the last): the single-widget pages are titled for what they show.
for (const [path, title, body] of [
  ['logs', 'Logs', 'button.follow'],
  ['map', 'Platform map', 'section.service'],
  ['mail', 'Mail', 'table.messages'],
  ['erasure', 'Erasure', 'table.holders'],
  ['runbooks', 'Runbooks', 'button.runbook'],
  ['transcript', 'Transcript', 'button.copy'],
] as const) {
  test(`the built-in ${title} page renders its widget`, async ({ page }) => {
    await page.goto(`/${path}`);

    await expect(page.locator('gridster-item')).toHaveCount(1);
    await expect(page.locator('gridster-item .ws-head .ws-title')).toHaveText(title);
    await expect(page.locator(`gridster-item ${body}`).first()).toBeVisible();
    await expect(
      page
        .getByRole('navigation', { name: 'Pages' })
        .getByRole('link', { name: SCREENS.find((s) => s.path === path)?.label ?? path }),
    ).toHaveClass(/active/);
  });
}

// §4.2 (#375): what the operator was in the middle of survives a switch of page within the tab, and what unlocks a
// destructive step does not. The shell's links, not page.goto: a reload would empty everything and prove nothing.
test('input in flight survives leaving a page and coming back, and a pressed-once cause does not', async ({ page }) => {
  await page.goto('/logs');
  await page.getByPlaceholder('filter text').fill('proxying');
  await page.getByPlaceholder('correlation id').fill('fake-corr-0001');

  const nav = page.getByRole('navigation', { name: 'Pages' });
  await nav.getByRole('link', { name: 'Runbooks' }).click();
  await expect(page).toHaveURL(/\/runbooks$/);
  await page.getByRole('button', { name: /^outbox-growth/ }).click();
  const detail = page.getByRole('region', { name: 'outbox-growth' });
  await detail.getByRole('button', { name: /^Cause OutboxGrowth/ }).click();
  await expect(detail.getByRole('button', { name: 'Confirm: cause OutboxGrowth (outage)' })).toBeVisible();

  await nav.getByRole('link', { name: 'Logs' }).click();
  await expect(page).toHaveURL(/\/logs$/);
  await expect(page.getByPlaceholder('filter text')).toHaveValue('proxying');
  await expect(page.getByPlaceholder('correlation id')).toHaveValue('fake-corr-0001');

  await nav.getByRole('link', { name: 'Runbooks' }).click();
  // The runbook is still open; the first press of its cause is not kept, so the button asks to be pressed again.
  await expect(page.getByRole('region', { name: 'outbox-growth' })).toBeVisible();
  await expect(page.getByRole('button', { name: /^Cause OutboxGrowth/ })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Confirm: cause OutboxGrowth (outage)' })).toHaveCount(0);
});

test('the built-in API page renders the request widget beside the history widget', async ({ page }) => {
  await page.goto('/requests');

  await expect(page.locator('gridster-item .ws-head .ws-title')).toHaveText(['API request', 'API history']);
  await expect(page.locator('button.op').first()).toBeVisible();
  await expect(page.getByText('Nothing has been sent from this tab yet.')).toBeVisible();
});

test('the built-in Trace page follows the last Trace link, and loads the id in its route', async ({ page }) => {
  await page.goto('/trace/e2e-route-1');

  await expect(page.locator('gridster-item .ws-head .ws-title')).toHaveText('Trace');
  await expect(page.locator('p.summary')).toContainText('for e2e-route-1');
  await expect(page.getByText('Follows the last Trace link')).toBeVisible();
});

// §5.2: a correlation-id link in any widget re-points a Trace widget that follows, on the page it is on, instead of
// opening the Trace page. This page has a Mail widget, whose messages carry a correlation id each.
test('a correlation-id link re-points a Trace widget that follows on the same page', async ({ page }) => {
  await page.goto('/stack');
  await page.getByRole('button', { name: 'New page' }).click();
  await expect(page).toHaveURL(/\/page\/page-/);
  const here = page.url();

  await page.getByRole('button', { name: 'Add widget' }).click();
  await page.getByRole('menuitem', { name: 'Trace', exact: true }).click();
  await page.getByRole('menuitem', { name: 'Follows the last Trace link' }).click();
  await page.getByRole('button', { name: 'Add widget' }).click();
  await page.getByRole('menuitem', { name: 'Mail', exact: true }).click();
  await expect(page.locator('td.correlation a').first()).toBeVisible();
  const id = (await page.locator('td.correlation a').first().textContent())?.trim() ?? '';
  await expect(page.locator('p.summary')).toHaveCount(0);

  await page.locator('td.correlation a').first().click();

  await expect(page).toHaveURL(here);
  await expect(page.locator('p.summary')).toContainText(`for ${id}`);

  await page.getByRole('button', { name: 'Page actions' }).click();
  await page.getByRole('menuitem', { name: 'Delete' }).click();
  await expect(page).not.toHaveURL(here);
  // The delete is saved like any change; leave the shared host without the page.
  await expect(page.locator('.save-state')).toHaveCount(0, { timeout: 10_000 });
});

/**
 * The reads of one endpoint the page has sent, and how many of them have ended. A widget asks for its first read from its
 * constructor, and one already out answers for it; so once every widget that reads the endpoint has rendered, every
 * first read that will be sent has been, and `settled` counts them.
 */
interface Reads {
  sent: () => number;
  settled: () => Promise<number>;
}

function readsOf(page: Page, matches: (url: string) => boolean): Reads {
  let sent = 0;
  let ended = 0;
  page.on('request', (r) => {
    if (matches(r.url())) sent++;
  });
  const end = (r: Request): void => {
    if (matches(r.url())) ended++;
  };
  page.on('requestfinished', end);
  page.on('requestfailed', end);
  return {
    sent: () => sent,
    settled: async () => {
      await expect.poll(() => ended).toBe(sent);
      return sent;
    },
  };
}

/**
 * A minute on the page's fake clock (`page.clock.install()` before the page loads), longer than any widget's poll
 * interval, then a round trip to the host: a read a fired timer sent has been seen once the page's own later request
 * answers. The feeds' intervals are not imported: their modules load Angular, which this Node process cannot.
 */
async function runAMinute(page: Page): Promise<void> {
  await page.clock.runFor('01:00');
  await page.evaluate(() => fetch('/api/config').then((r) => r.status));
}

test.describe('the Platform map, configured', () => {
  // After it, whether it passed, failed or timed out: its retry expects the map not to poll.
  test.afterEach(async ({ page }) => {
    await resetPage(page, 'map');
  });

  test('the Platform map polls nothing until its auto-refresh is switched on in its settings', async ({ page }) => {
    const reads = readsOf(page, (url) => url.endsWith('/api/platform/map'));
    await page.clock.install();
    await page.goto('/map');
    await expect(page.locator('section.service').first()).toBeVisible();
    const first = await reads.settled();
    await runAMinute(page);
    expect(reads.sent()).toBe(first);

    await page.getByRole('button', { name: 'Edit layout' }).click();
    await page.getByRole('button', { name: 'Configure Platform map' }).click();
    await page.getByRole('menuitem', { name: 'Edit settings…' }).click();
    const settings = page.getByRole('form', { name: 'Settings of Platform map' });
    await settings.getByLabel('Refresh every 5 s').check();
    await settings.getByRole('button', { name: 'Apply' }).click();

    // The same clock drives the poll once it is on, so the minute above was one a poll would have filled. A tick is
    // skipped while a read is out, so each pass moves the clock again rather than counting on one jump.
    await expect
      .poll(async () => {
        await runAMinute(page);
        return reads.sent();
      })
      .toBeGreaterThan(first + 1);
  });
});

test('the built-in Broker page renders its six widgets, none polling until switched on', async ({ page }) => {
  const reads = readsOf(page, (url) => url.includes('/api/broker/queues'));
  await page.clock.install();
  await page.goto('/broker');

  await expect(page.locator('gridster-item .ws-head .ws-title')).toHaveText([
    'Queues',
    'BFF projection',
    'Dead-letter workbench',
    'Exchanges',
    'Permissions',
    'Bindings',
  ]);
  // Both widgets that read the queues have rendered, so each has asked for its first read; the BFF projection's is lazy.
  await expect(page.locator('table.queues tbody tr').first()).toBeVisible();
  await expect(page.locator('app-bff-projection-widget section.projection')).toBeAttached();
  // Read when the widgets appeared, and not again: each widget's auto-refresh is off by default.
  const first = await reads.settled();
  await runAMinute(page);
  expect(reads.sent()).toBe(first);
});

test('the built-in Scenario page renders the Scenario widget beside the Saga strip', async ({ page }) => {
  await page.goto('/scenario');

  await expect(page.locator('gridster-item .ws-head .ws-title')).toHaveText(['Scenario', 'Saga strip']);
  await expect(page.locator('gridster-item .ws-body > *')).toHaveCount(2);
  await expect(page.getByLabel('Script')).toHaveValue('deliver');
  await expect(page.locator('.saga-none')).toBeVisible();
});

test('the built-in Stack page renders its widgets, each with what it reads', async ({ page }) => {
  await page.goto('/stack');

  await expect(page.locator('gridster-item .ws-head .ws-title')).toHaveText([
    'Workstation doctor',
    'Compose services',
    'Stack controls',
    'Alerts',
    'Job output',
    'Reachability',
    'Golden signals',
    'Load run',
    'Stress run',
    'Reference client',
    'Outbox',
  ]);
  // A frame renders before its lazy component loads, so wait for every body to hold one before reading its state.
  await expect(page.locator('gridster-item .ws-body > *')).toHaveCount(11);
  await expect(page.locator('gridster-item .loading')).toHaveCount(0);
  await expect(
    page.getByRole('region', { name: 'Workstation' }).locator('table.doctor tbody tr').first(),
  ).toBeVisible();
  await expect(page.locator('table.services tbody tr').first()).toBeVisible();
  await expect(page.getByRole('navigation', { name: 'Pages' }).getByRole('link', { name: 'Stack' })).toHaveClass(
    /active/,
  );
});

test('a page made, filled, resized and rearranged is found as it was left after a reload', async ({ page }) => {
  // Tall enough for all three default-size widgets, so every corner and header the walk drags is on screen.
  await page.setViewportSize({ width: 1280, height: 3000 });
  const title = `Walk ${Date.now()}`;
  await page.goto('/stack');

  await page.getByRole('button', { name: 'New page' }).click();
  await expect(page).toHaveURL(/\/page\/page-/);
  const name = page.getByRole('textbox', { name: 'Page title' });
  await name.fill(title);
  await name.press('Enter');

  for (const widget of ['Logs', 'Platform map', 'Mail']) {
    await page.getByRole('button', { name: 'Add widget' }).click();
    await page.getByRole('menuitem', { name: widget, exact: true }).click();
  }
  const titles = page.locator('gridster-item .ws-head .ws-title');
  await expect(titles).toHaveText(['Logs', 'Platform map', 'Mail']);
  // `page.mouse` skips the actionability checks, so a closing menu's backdrop would take the first press.
  await expect(page.locator('.cdk-overlay-backdrop')).toHaveCount(0);

  const items = page.locator('gridster-item');
  const first = items.nth(0);
  const mail = items.nth(2);

  // Halve the first widget from its south-east corner, then halve Mail and drag it by its header beside the first.
  const before = (await first.boundingBox())!;
  const resized = await halve(page, first);
  expect(resized.width).toBeLessThan(before.width);
  expect(resized.height).toBeLessThan(before.height);
  await halve(page, mail);
  const head = (await mail.locator('.ws-head').boundingBox())!;
  await page.mouse.move(head.x + 40, head.y + head.height / 2);
  await page.mouse.down();
  await page.mouse.move(resized.x + resized.width + 60, resized.y + 15, { steps: 25 });
  await page.mouse.up();
  const moved = (await mail.boundingBox())!;
  expect(moved.x).toBeGreaterThan(resized.x + resized.width - 10);

  // The save is debounced; wait for the bar to stop saying it is unsaved or saving.
  await expect(page.locator('.save-state')).toHaveCount(0, { timeout: 10_000 });
  await page.reload();

  await expect(page.getByRole('navigation', { name: 'Pages' }).getByRole('link', { name: title })).toHaveClass(
    /active/,
  );
  await expect(titles).toHaveText(['Logs', 'Platform map', 'Mail']);
  const reloaded = (await first.boundingBox())!;
  expect(Math.abs(reloaded.height - resized.height)).toBeLessThan(2);
  expect(reloaded.width).toBeLessThan(before.width);
  const mailReloaded = (await mail.boundingBox())!;
  expect(mailReloaded.x).toBeGreaterThan(reloaded.x + reloaded.width - 10);
  expect(Math.abs(mailReloaded.y - reloaded.y)).toBeLessThan(2);

  await page.getByRole('button', { name: 'Page actions' }).click();
  await page.getByRole('menuitem', { name: 'Delete' }).click();
  await expect(page.getByRole('navigation', { name: 'Pages' }).getByRole('link', { name: title })).toHaveCount(0);
  // The delete is saved like any change; leave the shared host without the page.
  await expect(page.locator('.save-state')).toHaveCount(0, { timeout: 10_000 });
});

// #891: no wait for the debounce here. The browser asks first, since the save is not made yet, and leaving anyway
// sends it as the page goes.
test('an edit followed at once by a reload is asked about, and is there afterwards', async ({ page }) => {
  const title = `Hasty ${Date.now()}`;
  await page.goto('/stack');
  await page.getByRole('button', { name: 'New page' }).click();
  await expect(page).toHaveURL(/\/page\/page-/);
  // The new page is saved first, so what the reload risks below is the rename alone.
  await expect(page.locator('.save-state')).toHaveCount(0, { timeout: 10_000 });
  const asked: string[] = [];
  page.on('dialog', (dialog) => {
    asked.push(dialog.type());
    void dialog.accept();
  });

  const name = page.getByRole('textbox', { name: 'Page title' });
  await name.fill(title);
  await name.press('Enter');
  await page.reload();

  await expect(page.getByRole('navigation', { name: 'Pages' }).getByRole('link', { name: title })).toHaveClass(
    /active/,
  );
  expect(asked).toEqual(['beforeunload']);

  await page.getByRole('button', { name: 'Page actions' }).click();
  await page.getByRole('menuitem', { name: 'Delete' }).click();
  await expect(page.getByRole('navigation', { name: 'Pages' }).getByRole('link', { name: title })).toHaveCount(0);
  await expect(page.locator('.save-state')).toHaveCount(0, { timeout: 10_000 });
});

/** Drags a widget's south-east corner up and left by half its size, and answers its new box. */
async function halve(page: Page, item: Locator) {
  const box = (await item.boundingBox())!;
  const corner = (await item.locator('.handle-se').boundingBox())!;
  await page.mouse.move(corner.x + corner.width / 2, corner.y + corner.height / 2);
  await page.mouse.down();
  await page.mouse.move(corner.x - box.width / 2, corner.y - box.height / 2, { steps: 10 });
  await page.mouse.up();
  return (await item.boundingBox())!;
}

test('a widget type with one preset is added in one press, and one with several opens its presets', async ({
  page,
}) => {
  await page.goto('/stack');
  await page.getByRole('button', { name: 'New page' }).click();
  await expect(page).toHaveURL(/\/page\/page-/);
  const made = page.url();

  await page.getByRole('button', { name: 'Add widget' }).click();
  await page.getByRole('menuitem', { name: 'Reachability' }).click();
  await page.getByRole('button', { name: 'Add widget' }).click();
  await page.getByRole('menuitem', { name: 'Alerts' }).click();
  await page.getByRole('menuitem', { name: 'Firing only' }).click();

  await expect(page.locator('gridster-item .ws-head .ws-title')).toHaveText(['Reachability', 'Alerts (firing)']);
  await expect(page.locator('gridster-item .reachability span.up').first()).toBeVisible();
  await expect(page.locator('.cdk-overlay-backdrop')).toHaveCount(0);

  await page.getByRole('button', { name: 'Page actions' }).click();
  await page.getByRole('menuitem', { name: 'Delete' }).click();
  // The open page moves on once the delete lands; only then is waiting for the save to settle a wait for this one.
  await expect(page).not.toHaveURL(made);
  // The delete is saved like any change; leave the shared host without the page.
  await expect(page.locator('.save-state')).toHaveCount(0, { timeout: 10_000 });
});

test('the layout is locked until Edit layout', async ({ page }) => {
  await page.goto('/logs');

  // The widget is rendered first, so the count of none below is of a grid that is there, not of an empty page.
  await expect(page.locator('gridster-item .ws-head .ws-title')).toHaveCount(1);
  await expect(page.locator('gridster-item .handle-se')).toHaveCount(0);
  await page.getByRole('button', { name: 'Edit layout' }).click();
  await expect(page.locator('gridster-item .handle-se')).toHaveCount(1);
  await page.getByRole('button', { name: 'Done' }).click();
  await expect(page.locator('gridster-item .handle-se')).toHaveCount(0);
});

test('the palette lists the pages', async ({ page }) => {
  await page.goto('/stack');

  await openPalette(page);
  await page.keyboard.type('transcript');
  await page.keyboard.press('Enter');

  await expect(page).toHaveURL(/\/transcript$/);
});

test('a widget is configured by a preset and maximised to the page, then restored', async ({ page }) => {
  await page.goto('/stack');
  await page.getByRole('button', { name: 'New page' }).click();
  await expect(page).toHaveURL(/\/page\/page-/);
  const made = page.url();

  await page.getByRole('button', { name: 'Add widget' }).click();
  await page.getByRole('menuitem', { name: 'Alerts' }).click();
  await page.getByRole('menuitem', { name: 'Every rule' }).click();
  await page.getByRole('button', { name: 'Add widget' }).click();
  await page.getByRole('menuitem', { name: 'Reachability' }).click();
  await expect(page.locator('.cdk-overlay-backdrop')).toHaveCount(0);

  const titles = page.locator('gridster-item .ws-head .ws-title');
  await expect(titles).toHaveText(['Alerts', 'Reachability']);
  // A type with a choice to make, or a setting to write, has a configure control, and only while editing.
  await expect(page.getByRole('button', { name: 'Configure Alerts' })).toBeVisible();
  await page.getByRole('button', { name: 'Configure Alerts' }).click();
  await page.getByRole('menuitem', { name: 'Firing only' }).click();
  await expect(titles).toHaveText(['Alerts (firing)', 'Reachability']);

  // A setting no preset holds is written in the settings panel the menu opens.
  await page.getByRole('button', { name: 'Configure Reachability' }).click();
  await page.getByRole('menuitem', { name: 'Edit settings…' }).click();
  const settings = page.getByRole('form', { name: 'Settings of Reachability' });
  // Focus moves into the panel when it opens and back to the configure button when it closes.
  await expect(settings.getByRole('textbox')).toBeFocused();
  await settings.getByRole('textbox').fill('gateway, grafana');
  await settings.getByRole('button', { name: 'Apply' }).click();
  await expect(settings).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Configure Reachability (gateway, grafana)' })).toBeFocused();
  await expect(titles).toHaveText(['Alerts (firing)', 'Reachability (gateway, grafana)']);

  await page.getByRole('button', { name: 'Maximise Alerts (firing)' }).click();
  await expect(page.locator('gridster-item')).toHaveCount(0);
  await expect(page.locator('.ws-maximised .ws-title')).toHaveText('Alerts (firing)');
  await page.getByRole('button', { name: 'Restore Alerts (firing) to the page' }).click();
  await expect(titles).toHaveText(['Alerts (firing)', 'Reachability (gateway, grafana)']);

  await page.getByRole('button', { name: 'Page actions' }).click();
  await page.getByRole('menuitem', { name: 'Delete' }).click();
  await expect(page).not.toHaveURL(made);
  await expect(page.locator('.save-state')).toHaveCount(0, { timeout: 10_000 });
});

test('a note is added from a preset, draws its diagram, and is written in place while editing', async ({ page }) => {
  await page.goto('/stack');
  await page.getByRole('button', { name: 'New page' }).click();
  await expect(page).toHaveURL(/\/page\/page-/);
  const made = page.url();

  await page.getByRole('button', { name: 'Add widget' }).click();
  await page.getByRole('menuitem', { name: 'Note' }).click();
  await page.getByRole('menuitem', { name: 'Architecture diagram' }).click();
  await expect(page.locator('.cdk-overlay-backdrop')).toHaveCount(0);

  // While editing, the note is its source; the title is its first heading.
  await expect(page.locator('gridster-item .ws-head .ws-title')).toHaveText('Architecture');
  await expect(page.getByRole('textbox', { name: 'Note text' })).toHaveValue(/flowchart LR/);

  // The preset's drawing survives the sanitiser whole: its text, its edges and their arrowheads.
  await page.getByRole('button', { name: 'Done' }).click();
  const architecture = page.locator('gridster-item app-mermaid-diagram .drawing svg');
  await expect(architecture).toContainText('Admin.Host');
  expect(await architecture.locator('path').count()).toBeGreaterThan(10);
  expect(await architecture.locator('.edgePaths .marker').count()).toBeGreaterThan(0);
  await page.getByRole('button', { name: 'Edit layout' }).click();

  await page
    .getByRole('textbox', { name: 'Note text' })
    .fill('# Mine\n\nHello <script>x</script>\n\n```mermaid\nflowchart LR\n  a["one"] --> b["two"]\n```');
  await page.getByRole('button', { name: 'Done' }).click();

  // Done: the text is rendered as text, and Mermaid, loaded now, has drawn the fence.
  await expect(page.locator('gridster-item .ws-head .ws-title')).toHaveText('Mine');
  await expect(page.locator('gridster-item .ws-body p')).toHaveText('Hello <script>x</script>');
  const drawing = page.locator('gridster-item app-mermaid-diagram .drawing svg');
  await expect(drawing).toBeVisible();
  await expect(drawing).toContainText('one');
  await expect(drawing).toContainText('two');
  await expect(page.locator('gridster-item script')).toHaveCount(0);

  await page.getByRole('button', { name: 'Page actions' }).click();
  await page.getByRole('menuitem', { name: 'Delete' }).click();
  await expect(page).not.toHaveURL(made);
  await expect(page.locator('.save-state')).toHaveCount(0, { timeout: 10_000 });
});

// §8.2 against the fake Grafana's recording of demo-trace-0001: two inbound requests, the dispatcher's send and two
// consumes across the broker are arrows, and every arrow is listed with its own Explore link.
test('a request sequence widget draws the trace of a correlation id as a sequence diagram', async ({ page }) => {
  await page.goto('/stack');
  await page.getByRole('button', { name: 'New page' }).click();
  await expect(page).toHaveURL(/\/page\/page-/);
  const made = page.url();

  await page.getByRole('button', { name: 'Add widget' }).click();
  await page.getByRole('menuitem', { name: 'Request sequence' }).click();
  await page.getByRole('menuitem', { name: 'Request sequence' }).last().click();
  await expect(page.locator('.cdk-overlay-backdrop')).toHaveCount(0);
  await page.getByRole('button', { name: 'Done' }).click();

  await page.getByLabel('Correlation id').fill('demo-trace-0001');
  await page.getByRole('button', { name: 'Draw', exact: true }).click();

  const drawing = page.locator('gridster-item app-mermaid-diagram .drawing svg');
  await expect(drawing).toBeVisible();
  await expect(drawing).toContainText('Caller');
  await expect(drawing).toContainText('Gateway.Api');
  const arrows = page.locator('gridster-item ol.arrows li');
  expect(await arrows.count()).toBeGreaterThanOrEqual(5);
  await expect(arrows.first().locator('a.explore')).toHaveAttribute('href', /^http:\/\/localhost:3000\/explore\?/);

  await page.getByRole('button', { name: 'Page actions' }).click();
  await page.getByRole('menuitem', { name: 'Delete' }).click();
  await expect(page).not.toHaveURL(made);
  await expect(page.locator('.save-state')).toHaveCount(0, { timeout: 10_000 });
});

// §8.1 against the fake map: Cytoscape draws a canvas, so the nodes are read from the list under it, which is also the
// operator's keyboard route to a node. The fake broker lists ordering-catalog-events with a parked twin, and a click on
// a queue opens the Broker page, since this page has no Queues widget or dead-letter workbench to open it in.
test('a platform diagram widget draws the fake map and a queue click opens the Broker page', async ({ page }) => {
  await page.goto('/stack');
  await page.getByRole('button', { name: 'New page' }).click();
  await expect(page).toHaveURL(/\/page\/page-/);
  const made = page.url();

  await page.getByRole('button', { name: 'Add widget' }).click();
  await page.getByRole('menuitem', { name: 'Platform diagram' }).click();
  await expect(page.locator('.cdk-overlay-backdrop')).toHaveCount(0);
  await page.getByRole('button', { name: 'Done' }).click();

  const widget = page.locator('gridster-item app-topology-widget');
  await expect(widget.locator('.graph canvas').first()).toBeVisible();
  // A canvas is blank until Cytoscape has laid the nodes out and painted them: some layer must hold a painted pixel.
  await expect
    .poll(() =>
      widget.locator('.graph canvas').evaluateAll((canvases) =>
        canvases.some((c) => {
          const canvas = c as HTMLCanvasElement;
          const pixels = canvas.getContext('2d')?.getImageData(0, 0, canvas.width, canvas.height).data;
          return pixels !== undefined && pixels.some((value, i) => i % 4 === 3 && value > 0);
        }),
      ),
    )
    .toBe(true);
  await expect(widget.locator('.auto')).toContainText('Refreshes every 5 s');
  const nodes = widget.getByRole('list', { name: 'Nodes of the diagram' });
  await expect(nodes.getByRole('button', { name: 'ordering', exact: true })).toBeVisible();
  await expect(
    nodes.locator('li', { has: page.getByRole('button', { name: 'ordering-catalog-events_error' }) }),
  ).toHaveCount(0);
  await expect(
    nodes.locator('li', { has: page.getByRole('button', { name: 'ordering-catalog-events', exact: true }) }),
  ).toContainText('parked: error 1');
  await expect(widget.getByRole('region', { name: 'Disagreements' })).toHaveCount(0);

  await nodes.getByRole('button', { name: 'ordering-catalog-events', exact: true }).click();
  await expect(page).toHaveURL(/\/broker$/);

  // Back by history, not a reload: the page is still the unsaved one, and is deleted from where it was made.
  await page.goBack();
  await expect(page).toHaveURL(made);
  await page.getByRole('button', { name: 'Page actions' }).click();
  await page.getByRole('menuitem', { name: 'Delete' }).click();
  await expect(page).not.toHaveURL(made);
  await expect(page.locator('.save-state')).toHaveCount(0, { timeout: 10_000 });
});

// §8.1: a click on a service points the Logs widget on the page at its Compose service as session state, so the saved
// page is not written (no save indicator appears) and the Logs widget says so and offers the way back.
test('a click on a service in the platform diagram points the Logs widget on the page at it without saving the page', async ({
  page,
}) => {
  await page.goto('/stack');
  await page.getByRole('button', { name: 'New page' }).click();
  await expect(page).toHaveURL(/\/page\/page-/);
  const made = page.url();

  await page.getByRole('button', { name: 'Add widget' }).click();
  await page.getByRole('menuitem', { name: 'Platform diagram' }).click();
  await page.getByRole('button', { name: 'Add widget' }).click();
  await page.getByRole('menuitem', { name: 'Logs', exact: true }).click();
  await page.getByRole('button', { name: 'Done' }).click();
  await expect(page.locator('.save-state')).toHaveCount(0, { timeout: 10_000 });

  // The indicator shows only while a save is pending or running, and a FakePlatform save ends inside an expect's
  // retry, so the saves themselves are counted, over a window well past the save's delay. SAVE_DELAY_MS is read from
  // its owner's source: importing workspace-service.ts loads a service this Node process cannot compile.
  const owner = await readFile(join(__dirname, '../src/app/workspace/workspace-service.ts'), 'utf8');
  const saveDelay = Number(/export const SAVE_DELAY_MS = (\d+);/.exec(owner)?.[1]);
  expect(saveDelay).toBeGreaterThan(0);
  let saves = 0;
  const countSave = (r: Request): void => {
    if (r.method() === 'PUT' && new URL(r.url()).pathname === '/api/workspace') saves++;
  };
  page.on('request', countSave);
  const nodes = page.getByRole('list', { name: 'Nodes of the diagram' });
  await nodes.getByRole('button', { name: 'ordering', exact: true }).click();

  await expect(page.locator('app-logs-widget .pointed')).toContainText('Pointed at ordering-api');
  await page.waitForTimeout(saveDelay + 1500);
  page.off('request', countSave);
  expect(saves).toBe(0);

  await page.locator('app-logs-widget button.unpoint').click();
  await expect(page.locator('app-logs-widget .pointed')).toHaveCount(0);

  await page.getByRole('button', { name: 'Page actions' }).click();
  await page.getByRole('menuitem', { name: 'Delete' }).click();
  // A count of none can hold before the save starts; once the open page has moved on, it is this delete's save.
  await expect(page).not.toHaveURL(made);
  await expect(page.locator('.save-state')).toHaveCount(0, { timeout: 10_000 });
});

test('the workspace is exported as a file, and an import replaces it only after the operator says so', async ({
  page,
}) => {
  await page.goto('/stack');
  await expect(page.locator('.save-state')).toHaveCount(0, { timeout: 10_000 });

  await page.getByRole('button', { name: 'Page actions' }).click();
  const download = page.waitForEvent('download');
  await page.getByRole('menuitem', { name: 'Export workspace' }).click();
  const file = await download;
  expect(file.suggestedFilename()).toBe('blueprint-admin-workspace.json');
  const text = await readFile((await file.path())!, 'utf8');
  expect(JSON.parse(text).pages.length).toBeGreaterThan(0);

  const choose = (name: string, content: string) =>
    page
      .locator('input[type=file]')
      .setInputFiles({ name, mimeType: 'application/json', buffer: Buffer.from(content) });

  // Not JSON: refused in the browser, with nothing sent.
  await choose('broken.json', '{');
  await expect(page.getByText('"broken.json" is not a workspace file: it is not JSON.')).toBeVisible();

  // JSON that is not a workspace: asked first, then the host's own validation answers.
  await choose('nope.json', '{"nope":true}');
  await expect(page.getByRole('alert')).toContainText('"nope.json"');
  await page.getByRole('button', { name: 'Replace', exact: true }).click();
  await expect(page.getByText(/"nope.json" was not imported/)).toBeVisible();

  // The export, imported back, is the workspace it was; cancelling the question replaces nothing.
  await choose('workspace.json', text);
  await expect(page.getByRole('alert')).toContainText('"workspace.json"');
  await page.getByRole('button', { name: 'Cancel' }).click();
  await expect(page.getByRole('alert')).toHaveCount(0);
  await choose('workspace.json', text);
  await page.getByRole('button', { name: 'Replace', exact: true }).click();
  await expect(page.getByText('Workspace replaced by "workspace.json".')).toBeVisible();
  await expect(page.getByRole('navigation', { name: 'Pages' }).getByRole('link', { name: 'Stack' })).toBeVisible();
});
