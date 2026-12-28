import { expect, test } from './fixtures';

// The shell around every page (#381, #383): a side navigation of the pages, and a top bar whose theme switch
// sets data-theme on <html> and survives a reload. Against the fake platform, which only supplies the config.
test('the side navigation reaches a page and marks it', async ({ page }) => {
  await page.goto('/stack');

  const nav = page.getByRole('navigation', { name: 'Pages' });
  await nav.getByRole('link', { name: 'Broker' }).click();

  await expect(page).toHaveURL(/\/broker$/);
  await expect(nav.getByRole('link', { name: 'Broker' })).toHaveClass(/active/);
});

test('the theme switch applies light and dark and is remembered', async ({ page }) => {
  await page.goto('/stack');
  const html = page.locator('html');

  await page.getByRole('radio', { name: 'dark theme' }).click();
  await expect(html).toHaveAttribute('data-theme', 'dark');
  await expect(html).toHaveCSS('color-scheme', 'dark');

  await page.reload();
  await expect(html).toHaveAttribute('data-theme', 'dark');
  await expect(page.getByRole('radio', { name: 'dark theme' })).toBeChecked();

  await page.getByRole('radio', { name: 'system theme' }).click();
  await expect(html).not.toHaveAttribute('data-theme');
});

test('the system theme follows the operating system preference', async ({ page }) => {
  await page.emulateMedia({ colorScheme: 'dark' });
  await page.goto('/stack');
  await expect(page.getByRole('radio', { name: 'system theme' })).toBeChecked();

  // The sum of the surface's RGB channels: under 200 is a dark surface, over 600 a light one.
  const surface = () =>
    page.locator('body').evaluate((body) =>
      getComputedStyle(body)
        .backgroundColor.match(/\d+/g)!
        .slice(0, 3)
        .reduce((sum, channel) => sum + Number(channel), 0),
    );
  await expect.poll(surface).toBeLessThan(200);

  await page.emulateMedia({ colorScheme: 'light' });
  await expect.poll(surface).toBeGreaterThan(600);
});
