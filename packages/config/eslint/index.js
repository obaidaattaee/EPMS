// Shared flat config: TypeScript + React hooks + i18n literal-string ban + EPMS rules.
import js from '@eslint/js';
import tseslint from 'typescript-eslint';
import reactHooks from 'eslint-plugin-react-hooks';
import i18next from 'eslint-plugin-i18next';
import epms from './plugin.js';

export default function epmsConfig({ tsconfigRootDir } = {}) {
  return tseslint.config(
    { ignores: ['dist/**', 'coverage/**', 'playwright-report/**', 'test-results/**'] },
    js.configs.recommended,
    ...tseslint.configs.recommended,
    {
      files: ['**/*.{ts,tsx}'],
      languageOptions: { parserOptions: { tsconfigRootDir } },
      plugins: { 'react-hooks': reactHooks, i18next, epms },
      rules: {
        ...reactHooks.configs.recommended.rules,
        'epms/no-role-checks': 'error',
        'epms/no-physical-direction': 'error',
        'i18next/no-literal-string': ['error', { mode: 'jsx-text-only' }],
        '@typescript-eslint/no-unused-vars': ['error', { argsIgnorePattern: '^_', varsIgnorePattern: '^_' }],
      },
    },
    {
      files: ['**/*.{js,mjs,cjs}'],
      languageOptions: { globals: { console: 'readonly', process: 'readonly', URL: 'readonly' } },
    },
    {
      // Tests may name roles to describe the seed templates they snapshot, and render literal fixtures.
      files: ['**/*.test.{ts,tsx}', '**/e2e/**', '**/*.spec.ts'],
      rules: { 'epms/no-role-checks': 'off', 'i18next/no-literal-string': 'off' },
    },
  );
}
