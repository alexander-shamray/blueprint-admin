// @ts-check
const eslint = require('@eslint/js');
const { defineConfig } = require('eslint/config');
const tseslint = require('typescript-eslint');
const angular = require('angular-eslint');

const TRANSLATED_TEMPLATES = [
  'src/app/app.html',
  'src/app/assistant/assistant-panel.html',
  'src/app/shared/command-palette/command-palette.html',
  'src/app/shared/drained-indicator/drained-indicator.ts/*.html',
  'src/app/shared/output-pane/output-pane.ts/*.html',
  'src/app/features/**/*.html',
  'src/app/features/**/*.ts/*.html',
  'src/app/workspace/*.ts/*.html',
  'src/app/assistant/*.ts/*.html',
  'src/app/workspace/workspace-grid.html',
  'src/app/workspace/widgets/**/*.html',
  'src/app/workspace/widgets/**/*.ts/*.html',
];

// The files `max-lines` does not bind. An entry goes when its file is split, and none is added: a new file over the
// limit is split instead.
const OVER_MAX_LINES = [
  'e2e/scenario.spec.ts',
  'e2e/workspace.spec.ts',
  'src/app/assistant/assistant-client.spec.ts',
  'src/app/assistant/assistant-panel.spec.ts',
  'src/app/core/host/host-types.ts',
  'src/app/features/api/api-widgets.spec.ts',
  'src/app/features/api/widgets/api-request-widget.ts',
  'src/app/features/scenario/scenario-run.spec.ts',
  'src/app/features/scenario/scenario-run.ts',
  'src/app/features/scenario/scenario-runner.ts',
  'src/app/features/scenario/scenario-widgets.spec.ts',
  'src/app/features/stack/stack-widgets.spec.ts',
  'src/app/shared/output-pane/output-pane.spec.ts',
  'src/app/shared/output-pane/output-pane.ts',
  'src/app/workspace/widgets.ts',
  'src/app/workspace/workspace-service.spec.ts',
];

module.exports = defineConfig([
  {
    files: ['**/*.ts'],
    extends: [
      eslint.configs.recommended,
      tseslint.configs.recommended,
      tseslint.configs.stylistic,
      angular.configs.tsRecommended,
    ],
    processor: angular.processInlineTemplates,
    rules: {
      '@angular-eslint/directive-selector': [
        'error',
        {
          type: 'attribute',
          prefix: 'app',
          style: 'camelCase',
        },
      ],
      '@angular-eslint/component-selector': [
        'error',
        {
          type: 'element',
          prefix: 'app',
          style: 'kebab-case',
        },
      ],
      'max-lines': ['error', { max: 400, skipBlankLines: true, skipComments: true }],
    },
  },
  {
    files: OVER_MAX_LINES,
    rules: { 'max-lines': 'off' },
  },
  {
    // A spec runs under the Content-Security-Policy check only through e2e/fixtures.ts's `test` (#868): one taken from
    // Playwright itself would stay green with a screen the policy breaks.
    files: ['e2e/**/*.spec.ts'],
    rules: {
      'no-restricted-imports': [
        'error',
        {
          paths: [
            {
              name: '@playwright/test',
              importNames: ['test', 'expect'],
              message: "Take test and expect from './fixtures', which fails a test on a CSP violation.",
            },
          ],
        },
      ],
    },
  },
  {
    files: ['**/*.html'],
    extends: [angular.configs.templateRecommended, angular.configs.templateAccessibility],
    rules: {},
  },
  {
    // The templates translated so far (AI assistant design §5.5): a literal in one of them without an i18n marker
    // would ship English in every language. The list grows with each workspace phase, and the final sweep replaces
    // it with every template. An inline template is linted as `<component>.ts/<n>_inline-template...html`. The rule
    // reads literal text and static attributes only: a word chosen inside an interpolation, or an attribute bound
    // with `[attr.x]`, is for the author to put through an `@if` branch or `$localize`.
    files: TRANSLATED_TEMPLATES,
    // A spec's host component is test scaffolding, not something an operator reads.
    ignores: ['**/*.spec.ts/**'],
    rules: {
      '@angular-eslint/template/i18n': [
        'error',
        // An icon's ligature and a key cap are names, not words; these attributes hold a token or an element's id.
        {
          checkId: false,
          ignoreTags: ['mat-icon', 'kbd'],
          ignoreAttributes: [
            'accept',
            'aria-autocomplete',
            'aria-controls',
            'aria-describedby',
            'aria-labelledby',
            'aria-live',
            'mode',
            'position',
            'referrerpolicy',
            'rel',
            'scope',
          ],
        },
      ],
    },
  },
]);
