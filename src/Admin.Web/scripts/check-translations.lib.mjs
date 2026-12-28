// The pure half of check-translations.mjs, so check-translations.test.mjs can hold it without an extraction.

const PLACEHOLDER = /\{(?:\$\w+|[A-Z_][A-Z0-9_]*)\}/y;
const HEADER = /\{\s*(\w+)\s*,\s*(plural|selectordinal|select)\s*,/y;
const CASE = /\s*(=\d+|\w+)\s*\{/y;

const at = (pattern, text, index) => {
  pattern.lastIndex = index;
  return pattern.exec(text);
};

// The index past the brace that closes the one at `open`, or -1 when none does.
const pastClose = (text, open) => {
  let depth = 0;
  for (let i = open; i < text.length; i++) {
    if (text[i] === '{') depth++;
    else if (text[i] === '}' && --depth === 0) return i + 1;
  }
  return -1;
};

// One ICU expression's cases by name, each with its text; null when what follows the header is not a list of cases.
const casesOf = (text, from, end) => {
  const cases = new Map();
  let i = from;
  while (text.slice(i, end).trim() !== '') {
    const head = at(CASE, text, i);
    if (!head) return null;
    const open = i + head[0].length - 1;
    i = pastClose(text, open);
    if (i < 0 || i > end) return null;
    cases.set(head[1], text.slice(open + 1, i - 1));
  }
  return cases;
};

// A message as its placeholders outside any ICU expression, and its ICU expressions in order. A brace that opens
// neither is text, so a misspelt `plural` is an ICU expression the message does not have.
const parse = (text) => {
  const placeholders = new Set();
  const icus = [];
  let i = 0;
  while (i < text.length) {
    const placeholder = at(PLACEHOLDER, text, i);
    if (placeholder) {
      placeholders.add(placeholder[0]);
      i += placeholder[0].length;
      continue;
    }
    const header = at(HEADER, text, i);
    const end = header ? pastClose(text, i) : -1;
    const cases = end < 0 ? null : casesOf(text, i + header[0].length, end - 1);
    if (cases) {
      icus.push({ variable: header[1], kind: header[2], cases });
      i = end;
      continue;
    }
    i++;
  }
  return { placeholders, icus };
};

const list = (values) => `[${[...values].sort().join(' ')}]`;
const headers = (icus) => `[${icus.map((icu) => `${icu.variable}, ${icu.kind}`).join('; ')}]`;

// The case names a translation's plural needs, by the language's own rules: `one few many other` in Russian.
const categoriesOf = (locale, kind) =>
  new Intl.PluralRules(locale, { type: kind === 'selectordinal' ? 'ordinal' : 'cardinal' }).resolvedOptions()
    .pluralCategories;

// What a translation gets wrong in the parts Angular fills in, each as the end of a sentence about the message. The
// placeholders are compared as sets, not counts, since a language may say one twice.
export const placeholderProblems = (source, translated, locale) => {
  const from = parse(source);
  const to = parse(translated);
  const problems = [];
  if (list(from.placeholders) !== list(to.placeholders)) {
    problems.push(`has placeholders ${list(to.placeholders)}, the source ${list(from.placeholders)}`);
  }
  if (headers(from.icus) !== headers(to.icus)) {
    problems.push(`has ICU expressions ${headers(to.icus)}, the source ${headers(from.icus)}`);
    return problems;
  }
  from.icus.forEach((icu, n) => problems.push(...caseProblems(icu, to.icus[n], locale)));
  return problems;
};

const caseProblems = (from, to, locale) => {
  const problems = [];
  const select = from.kind === 'select';
  const wanted = select ? [...from.cases.keys()] : categoriesOf(locale, from.kind);
  for (const name of wanted) {
    if (!to.cases.has(name)) problems.push(`lacks the case ${name} of ${from.variable}`);
  }
  for (const [name, text] of to.cases) {
    if (!select && name.startsWith('=')) {
      // A literal case may spell its number out, so it need hold nothing; what it does hold the source must have.
      const known = parse([...from.cases.values()].join(' ')).placeholders;
      const invented = [...parse(text).placeholders].filter((p) => !known.has(p));
      if (invented.length > 0) problems.push(`case ${name} has placeholders ${list(invented)} the source has not`);
      continue;
    }
    if (!wanted.includes(name)) {
      problems.push(`has a case ${name} of ${from.variable} that ${select ? 'the source' : locale} has not`);
      continue;
    }
    const counterpart = (select ? from.cases.get(name) : from.cases.get('other')) ?? '';
    problems.push(...placeholderProblems(counterpart, text, locale).map((p) => `case ${name} ${p}`));
  }
  return problems;
};

// The shipped languages with no translation file among `files`: the source needs none.
export const untranslated = (locales, source, files) =>
  locales.filter((id) => id !== source && !files.includes(`messages.${id}.json`));
