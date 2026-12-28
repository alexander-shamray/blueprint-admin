import { DOCUMENT } from '@angular/common';
import { InjectionToken, inject } from '@angular/core';

/** The names the host answers its whole API to (`LoopbackOriginGuard.LoopbackHosts`). */
const LOOPBACK = ['127.0.0.1', 'localhost', '[::1]'];

/**
 * Whether the page was opened at the phone's address (spec §8). The host answers at loopback and at that one name, so
 * any other name is it. The refusal is the host's; this only keeps the page from offering what it would refuse.
 */
export function isPhoneAddress(hostname: string): boolean {
  return !LOOPBACK.includes(hostname.toLowerCase());
}

/** Whether this page is the phone's view, for a widget that shows there without what a phone cannot use. */
export const PHONE_VIEW = new InjectionToken<boolean>('PHONE_VIEW', {
  providedIn: 'root',
  factory: () => isPhoneAddress(inject(DOCUMENT).location.hostname),
});
