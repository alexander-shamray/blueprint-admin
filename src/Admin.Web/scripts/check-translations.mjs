// The missing-translation check (AI assistant design §5.5), run by `npm run lint` after `ng extract-i18n` has
// written what the templates and `$localize` calls say now. Usage:
//
//   node scripts/check-translations.mjs <freshly extracted messages.en-US.json> [locale directory]
//
// It fails when the committed source file is not what extraction produced (a string was added, changed or removed
// without `npm run i18n:extract`), and when a shipped translation lacks a message, holds one no source has any more,
// leaves one empty, or gets a placeholder or a plural wrong, which would be refused or shown wrong at run time. It
// fails too when a language `LOCALES` ships has no file at all. So a new string cannot ship half-translated.
import { readFileSync, readdirSync } from 'node:fs';
import { join } from 'node:path';
import { LOCALES, SOURCE_LOCALE } from '../src/app/core/i18n/locales.ts';
import { placeholderProblems, untranslated } from './check-translations.lib.mjs';

const LOCALE_DIR = process.argv[3] ?? 'src/locale';
const SOURCE_FILE = `messages.${SOURCE_LOCALE}.json`;

const read = (path) => JSON.parse(readFileSync(path, 'utf8'));

const fresh = read(process.argv[2]).translations;
const committed = read(join(LOCALE_DIR, SOURCE_FILE)).translations;
const problems = [];

for (const [id, text] of Object.entries(fresh)) {
  if (committed[id] !== text) problems.push(`${SOURCE_FILE} lacks ${id} "${text}"`);
}
for (const id of Object.keys(committed)) {
  if (!(id in fresh)) problems.push(`${SOURCE_FILE} holds ${id}, which no template or $localize has any more`);
}
if (problems.length > 0) problems.push('Run `npm run i18n:extract` and translate what it adds.');

const translations = readdirSync(LOCALE_DIR).filter((f) => /^messages\..+\.json$/.test(f) && f !== SOURCE_FILE);
const shipped = LOCALES.map((l) => l.id);
for (const id of untranslated(shipped, SOURCE_LOCALE, translations)) {
  problems.push(`messages.${id}.json is missing, and LOCALES ships ${id}`);
}
for (const file of translations) {
  const { locale, translations: target } = read(join(LOCALE_DIR, file));
  if (file !== `messages.${locale}.json`) problems.push(`${file} says its locale is ${locale}`);
  for (const [id, text] of Object.entries(fresh)) {
    const translated = target[id];
    if (translated === undefined) problems.push(`${file} lacks ${id} "${text}"`);
    else if (translated.trim() === '') problems.push(`${file} leaves ${id} "${text}" empty`);
    else problems.push(...placeholderProblems(text, translated, locale).map((p) => `${file} ${id} ${p}`));
  }
  for (const id of Object.keys(target)) {
    if (!(id in fresh)) problems.push(`${file} holds ${id}, which no template or $localize has any more`);
  }
}

if (problems.length > 0) {
  console.error(problems.join('\n'));
  process.exit(1);
}
console.log(`Translations complete: ${Object.keys(fresh).length} messages in ${translations.join(', ')}.`);
