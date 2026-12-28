import { LOCALE_ID } from '@angular/core';
import { bootstrapApplication } from '@angular/platform-browser';
import { loadLocale } from './app/core/i18n/load-locale';
import { readChosenLocale } from './app/core/i18n/locales';
import { isPhoneAddress } from './app/core/phone/phone-view';

/** The console, or at the phone's address its view (spec §8): two roots, so neither loads the other's code. */
const loadRoot = () =>
  isPhoneAddress(location.hostname)
    ? Promise.all([import('./app/phone/phone-config'), import('./app/phone/phone-app').then((m) => m.PhoneApp)])
    : Promise.all([import('./app/app.config'), import('./app/app').then((m) => m.App)]);

// Translations load before the app's modules do (AI assistant design §5.5): a `$localize` evaluated when its module
// loads must find them already in place, so the app is imported only once they are.
loadLocale(readChosenLocale())
  .then(async (locale) => {
    document.documentElement.lang = locale;
    const [{ appConfig }, root] = await loadRoot();
    return bootstrapApplication(root, {
      ...appConfig,
      providers: [...appConfig.providers, { provide: LOCALE_ID, useValue: locale }],
    });
  })
  .catch((err) => console.error(err));
