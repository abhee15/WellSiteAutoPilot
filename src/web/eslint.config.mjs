import js from '@eslint/js';
import tseslint from 'typescript-eslint';
import reactHooks from 'eslint-plugin-react-hooks';
import jsxA11y from 'eslint-plugin-jsx-a11y';

export default tseslint.config(
  { ignores: ['dist/**', 'node_modules/**', 'src/api/generated/**'] },
  js.configs.recommended,
  ...tseslint.configs.recommended,
  {
    // Node-only scripts run outside the browser; older tests import their Node globals explicitly.
    files: ['scripts/**/*.mjs', 'tests/consistency.test.mjs'],
    languageOptions: { globals: { process: 'readonly', console: 'readonly', URL: 'readonly' } },
  },
  {
    // Served as it is, before the app, so it is a plain browser script.
    files: ['public/**/*.js'],
    languageOptions: { sourceType: 'script', globals: { window: 'readonly', document: 'readonly' } },
  },
  {
    files: ['**/*.{ts,tsx}'],
    plugins: { 'react-hooks': reactHooks },
    rules: {
      ...reactHooks.configs.flat.recommended.rules,
      'react-hooks/exhaustive-deps': 'warn',
      // Off until the code they flag is reworked; see docs/development/themes-plan.md. They report patterns the
      // React Compiler cannot optimise (this app does not use it): loading state set inside an effect, "now" read
      // while rendering a relative time, and refs read while rendering.
      'react-hooks/set-state-in-effect': 'off',
      'react-hooks/purity': 'off',
      'react-hooks/refs': 'off',
    },
  },
  {
    files: ['src/**/*.tsx'],
    ...jsxA11y.flatConfigs.recommended,
    rules: {
      ...jsxA11y.flatConfigs.recommended.rules,
      // A labelled section states its region role on purpose.
      'jsx-a11y/no-redundant-roles': ['error', { section: ['region'] }],
      // A named region that scrolls must take focus, or the keyboard cannot reach what is out of view.
      'jsx-a11y/no-noninteractive-tabindex': ['error', { roles: ['tabpanel', 'region'] }],
    },
  },
);
