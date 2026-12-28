// The missing-translation check's own cases, run by `npm run i18n:check` before the check itself.
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { test } from 'node:test';
import { placeholderProblems, untranslated } from './check-translations.lib.mjs';

const SOURCE = '{VAR_PLURAL, plural, =1 {1 event} other {{INTERPOLATION} events}}';
const RUSSIAN =
  '{VAR_PLURAL, plural, =1 {1 событие} one {{INTERPOLATION} событие} few {{INTERPOLATION} события} many {{INTERPOLATION} событий} other {{INTERPOLATION} события}}';
const problems = (translated, source = SOURCE) => placeholderProblems(source, translated, 'ru-RU');

test('a translation with every placeholder and every plural form passes', () => {
  assert.deepEqual(problems(RUSSIAN), []);
  assert.deepEqual(problems('{$b} и {$a}, {$a}', '{$a} and {$b}'), []);
  assert.deepEqual(problems('скобка { и } просто текст', 'a brace { and } as text'), []);
});

test('a dropped or invented placeholder is named', () => {
  assert.deepEqual(problems('нет', 'no {$a}'), ['has placeholders [], the source [{$a}]']);
  assert.deepEqual(problems('{$b}', 'none'), ['has placeholders [{$b}], the source []']);
});

test('a plural dropped, misspelt or on another variable is refused', () => {
  for (const wrong of [
    '{INTERPOLATION} событий',
    RUSSIAN.replace('plural,', 'plurl,'),
    RUSSIAN.replace('VAR_PLURAL', 'VAR_PLURAL_1'),
    RUSSIAN.replace('plural,', 'select,'),
    RUSSIAN.slice(0, -1),
  ]) {
    assert.match(problems(wrong).join('\n'), /has ICU expressions \[.*\], the source \[VAR_PLURAL, plural\]/, wrong);
  }
});

test('a plural case that lost its number is named, and a literal case may spell it out', () => {
  assert.deepEqual(problems(RUSSIAN.replace('few {{INTERPOLATION} события}', 'few {события}')), [
    'case few has placeholders [], the source [{INTERPOLATION}]',
  ]);
  assert.deepEqual(problems(RUSSIAN.replace('=1 {1 событие}', '=1 {{OTHER} событие}')), [
    'case =1 has placeholders [{OTHER}] the source has not',
  ]);
});

test('a plural form the language needs is asked for, and one it does not have is refused', () => {
  assert.deepEqual(problems(RUSSIAN.replace('few {', 'fev {')), [
    'lacks the case few of VAR_PLURAL',
    'has a case fev of VAR_PLURAL that ru-RU has not',
  ]);
});

test('a select keeps the cases of the source, each with its own placeholders', () => {
  const source = '{VAR_SELECT, select, up {{A} is up} other {{B}}}';
  assert.deepEqual(problems('{VAR_SELECT, select, up {{A} работает} other {{B}}}', source), []);
  assert.deepEqual(problems('{VAR_SELECT, select, up {{B}} other {{B}}}', source), [
    'case up has placeholders [{B}], the source [{A}]',
  ]);
  assert.deepEqual(problems('{VAR_SELECT, select, other {{B}}}', source), ['lacks the case up of VAR_SELECT']);
});

test('a shipped language with no file is named, and the source needs none', () => {
  assert.deepEqual(untranslated(['en-US', 'ru-RU', 'fr-FR'], 'en-US', ['messages.ru-RU.json']), ['fr-FR']);
});

const script = fileURLToPath(new URL('./check-translations.mjs', import.meta.url));

const check = (files) => {
  const dir = mkdtempSync(join(tmpdir(), 'check-translations-'));
  try {
    const source = JSON.stringify({ locale: 'en-US', translations: { 1: SOURCE } });
    writeFileSync(join(dir, 'fresh.json'), source);
    writeFileSync(join(dir, 'messages.en-US.json'), source);
    for (const [name, content] of Object.entries(files)) writeFileSync(join(dir, name), JSON.stringify(content));
    return spawnSync(process.execPath, [script, join(dir, 'fresh.json'), dir], { encoding: 'utf8' });
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
};

test('the script passes a whole translation and fails a broken one', () => {
  const whole = check({ 'messages.ru-RU.json': { locale: 'ru-RU', translations: { 1: RUSSIAN } } });
  assert.equal(whole.status, 0, whole.stderr);
  const broken = check({ 'messages.ru-RU.json': { locale: 'ru-RU', translations: { 1: '{INTERPOLATION} событий' } } });
  assert.equal(broken.status, 1);
  assert.match(broken.stderr, /messages\.ru-RU\.json 1 has ICU expressions/);
});

test('the script fails when a language LOCALES ships has no file', () => {
  const result = check({});
  assert.equal(result.status, 1);
  assert.match(result.stderr, /messages\.ru-RU\.json is missing/);
});
