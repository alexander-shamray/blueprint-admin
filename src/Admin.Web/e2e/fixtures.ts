import { test as base, expect } from '@playwright/test';

/**
 * Every spec's `test`: the one Playwright exports, with a check after each test that no page in its context logged a
 * Content-Security-Policy violation. The smoke runs every screen against the host's real header
 * (`src/Admin.Host/Security/ContentSecurityPolicy.cs`), so a script, style, image or eval the policy refuses fails here
 * rather than leaving a screen broken or unstyled with every gate green (#868).
 */
export const test = base.extend<{ policyHeld: void }>({
  policyHeld: [
    async ({ context }, use) => {
      const refused: string[] = [];
      context.on('console', (message) => {
        if (message.type() === 'error' && message.text().includes('Content Security Policy')) {
          refused.push(`${message.location().url}: ${message.text()}`);
        }
      });

      await use();

      expect(refused, 'a page broke the console Content-Security-Policy').toEqual([]);
    },
    { auto: true },
  ],
});

export { expect };
