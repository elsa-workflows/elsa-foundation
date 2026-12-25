// @ts-check
import js from '@eslint/js';
import tseslint from 'typescript-eslint';
import reactHooks from 'eslint-plugin-react-hooks';
import jsxA11y from 'eslint-plugin-jsx-a11y';
import globals from 'globals';
import studioModule from './ui/src/lint/eslint.mjs';

/**
 * Root flat ESLint config for all workspace packages (issue #185).
 *
 * Scope: a fast correctness gate, not a formatter. We run typescript-eslint
 * in its non-type-checked "recommended" mode to keep lint fast across the
 * 13 client packages. Stylistic rules are intentionally omitted.
 */
export default tseslint.config(
  {
    // Global ignores — must be a standalone object (no other keys) to apply repo-wide.
    ignores: [
      'studio/artifacts/**',
      '**/dist/**',
      '**/node_modules/**',
      '**/wwwroot/**',
      '**/build/**',
      '**/coverage/**',
      '**/*.min.js',
      '**/vite-env.d.ts',
    ],
  },
  js.configs.recommended,
  ...tseslint.configs.recommended,
  {
    files: ['**/*.{ts,tsx}'],
    plugins: {
      'react-hooks': reactHooks,
      'jsx-a11y': jsxA11y,
    },
    languageOptions: {
      ecmaVersion: 2022,
      sourceType: 'module',
      globals: {
        ...globals.browser,
        ...globals.es2022,
      },
      parserOptions: {
        ecmaFeatures: { jsx: true },
      },
    },
    rules: {
      // Rules of Hooks is a hard correctness error.
      'react-hooks/rules-of-hooks': 'error',
      // Exhaustive-deps stays a warning: a 552-line effect-heavy hook exists and
      // mass dependency-array refactors are out of scope for this gate (#185).
      'react-hooks/exhaustive-deps': 'warn',
      // Keep an existing jsx-a11y/no-autofocus disable directive meaningful.
      'jsx-a11y/no-autofocus': 'warn',
      // Allow intentionally-unused args/vars when prefixed with `_`.
      '@typescript-eslint/no-unused-vars': [
        'warn',
        {
          argsIgnorePattern: '^_',
          varsIgnorePattern: '^_',
          caughtErrorsIgnorePattern: '^_',
          ignoreRestSiblings: true,
        },
      ],
      // Downgraded to warn: the SDK type surface intentionally uses named
      // `interface X extends Y {}` aliases for readable public contracts, and
      // those files are being edited by other agents concurrently (#185).
      '@typescript-eslint/no-empty-object-type': 'warn',
    },
  },
  {
    // A hash of JSON comes from the SDK's hashJson functions, which hash one canonical form (docs/serialization.md).
    // So shipped code reaches no other digest. One that hashes something else says so in a disable directive.
    files: ['studio/{src,ui}/**/*.{js,mjs,cjs,ts,tsx}', 'extensions/*/studio/**/*.{js,mjs,cjs,ts,tsx}'],
    ignores: [
      '**/__tests__/**',
      '**/scripts/**',
      '**/*.{test,spec}.{ts,tsx}',
      'studio/src/essentials/Elsa.Studio.Hosting/Client/src/sdk/jsonHashInput.ts',
    ],
    rules: {
      'no-restricted-syntax': ['error', ...[
        ":matches(MemberExpression > .property, ObjectPattern > Property > .key):matches([name='subtle'], [value='subtle'])",
        ':matches(ImportDeclaration, ExportNamedDeclaration, ExportAllDeclaration, ImportExpression) > ' +
          'Literal.source[value=/(^|[^a-z])(crypto|crypto-js|sha\\.?js|sha-?(1|256|512)|hashes|hash-wasm|hash\\.js)([^a-z]|$)/i]',
      ].map(selector => ({
        selector,
        message: 'Hash JSON with hashJson, hashJsonText or hashJsonTextAsync from @elsa-workflows/studio-sdk.',
      }))],
    },
  },
  {
    // The SDK and Studio's shell are separate bundles. Through a relative import, the shell would get a second copy of
    // the SDK's classes and state, and `instanceof StudioHttpError` would never match.
    files: ['studio/src/essentials/Elsa.Studio.Hosting/Client/src/app/**/*.{ts,tsx}'],
    ignores: ['**/__tests__/**'],
    rules: {
      'no-restricted-imports': ['error', {
        patterns: [{ regex: '^(\\.\\./)+(sdk|auth)(/|$)', message: 'Import from @elsa-workflows/studio-sdk.' }],
      }],
    },
  },
  {
    ...studioModule,
    files: ['studio/src/essentials/**/*.tsx', 'extensions/*/studio/**/*.tsx'],
    // These screens predate the shared components. Take a module out when its screens are rebuilt.
    ignores: [
      ...studioModule.ignores,
      'studio/src/essentials/{Elsa.Studio.Backends,Elsa.Studio.Hosting}/**',
      'extensions/{Dashboard,Decisions,Diagnostics.OpenTelemetry,Diagnostics.StructuredLogs,Elsa3,ExtensionBuilder,Identity,UserTasks,Workflows,Workflows.Dashboard}/**',
    ],
  },
  {
    // Test files legitimately reach for `any` when stubbing SDK/network shapes;
    // keep it a warning there so the correctness gate stays strict for app code.
    files: ['**/__tests__/**', '**/*.{test,spec}.{ts,tsx}'],
    rules: {
      '@typescript-eslint/no-explicit-any': 'warn',
    },
  },
  {
    // Config and Node-side tooling files run in a Node environment. This includes the
    // standalone node scripts (repo-root scripts/ and per-package scripts/ dirs, e.g.
    // scripts/prepare-npm-package.mjs and the UI kit's build-styles.mjs) which use
    // `process`/`console` and are executed with `node`, never shipped to the browser.
    files: [
      '**/*.config.{js,ts,mjs,cjs}',
      '**/vite.*.config.ts',
      'studio/scripts/**/*.mjs',
      'studio/src/**/scripts/**/*.mjs',
      'studio/ui/scripts/*.mjs',
      'studio/tests/**/scripts/**/*.mjs',
      'studio/examples/**/scripts/**/*.mjs',
      'extensions/*/studio/**/scripts/**/*.mjs',
    ],
    languageOptions: {
      globals: {
        ...globals.node,
      },
    },
  },
);
