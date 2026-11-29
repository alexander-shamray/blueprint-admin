import { expect, test } from '@playwright/test';

// The Runbooks screen against the fake platform (src/Admin.Host/Fakes/RunbookRecordings.cs): four entries of the game
// day's catalogue, three runbook texts, and a cause that fires its alert in the alert read until Undo takes it back.
test('a runbook is caused, watched firing beside its text, and undone', async ({ page }) => {
  await page.goto('/runbooks');
  await expect(page.getByRole('button', { name: /^stuck-saga/ })).toContainText('[no script]');

  await page.getByRole('button', { name: /^outbox-growth/ }).click();
  const detail = page.getByRole('region', { name: 'outbox-growth' });
  const text = page.getByRole('region', { name: 'Runbook text' });
  await expect(text.getByRole('heading', { level: 3 })).toContainText('Runbook');
  await expect(detail.locator('td.state')).toHaveText('[inactive]');

  // An outage takes two buttons: Cause arms it, and the Confirm button that appears names what it costs and sends. A
  // double-click on Cause only arms: the host is asked to cause nothing.
  const causes: string[] = [];
  page.on('request', (request) => {
    if (request.method() === 'POST' && request.url().endsWith('/cause')) causes.push(request.url());
  });
  const cause = detail.getByRole('button', { name: /^Cause OutboxGrowth/ });
  const confirm = detail.getByRole('button', { name: 'Confirm: cause OutboxGrowth (outage)' });
  await cause.dblclick();
  await expect(confirm).toBeVisible();
  expect(causes).toEqual([]);
  await confirm.click();

  const log = page.getByRole('log', { name: 'Job output' });
  await expect(log).toContainText('game day: cause OK');
  await expect(log).toContainText('exited 0');
  await expect(detail.locator('td.state')).toHaveText('[firing]');

  // The tool's lines name the alert to wait for; the fake's alert answers at once, so the row has already settled.
  const awaited = page.getByRole('list', { name: 'Alerts awaited' });
  await expect(awaited).toContainText('OutboxGrowth fired');
  await expect(log).not.toContainText('causing OutboxGrowth');

  await detail.getByRole('button', { name: 'Undo' }).click();
  await expect(log).toContainText('game day: restore OK');
  await expect(detail.locator('td.state')).toHaveText('[inactive]');
  await expect(awaited).toContainText('OutboxGrowth cleared');
});

test('a cause that deletes data is not offered until the runbook name is typed', async ({ page }) => {
  await page.goto('/runbooks');
  await page.getByRole('button', { name: /^contact-refused/ }).click();
  const detail = page.getByRole('region', { name: 'contact-refused' });

  const cause = detail.getByRole('button', { name: 'Cause ContactReadRefused' });
  await expect(cause).toBeDisabled();
  await detail.getByLabel('Type contact-refused to confirm the cause').fill('contact-refused');
  await expect(cause).toBeEnabled();
  await cause.click();

  await expect(page.getByRole('log', { name: 'Job output' })).toContainText('game day: cause OK');
  await expect(detail.locator('td.state')).toHaveText('[firing]');

  await detail.getByRole('button', { name: 'Undo' }).click();
  await expect(detail.locator('td.state')).toHaveText('[inactive]');
});
