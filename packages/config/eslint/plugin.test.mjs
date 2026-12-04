// Self-test for the local rules: `node --test packages/config/eslint/plugin.test.mjs`
import { RuleTester } from 'eslint';
import { test } from 'node:test';
import plugin from './plugin.js';

const tester = new RuleTester({ languageOptions: { ecmaVersion: 2023, sourceType: 'module', parserOptions: { ecmaFeatures: { jsx: true } } } });

test('no-role-checks', () => {
  tester.run('no-role-checks', plugin.rules['no-role-checks'], {
    valid: ["can('doc.edit')", "const x = 'employees'"],
    invalid: [{ code: "if (role === 'policy_admin') {}", errors: 1 }, { code: 'const r = `employee`', errors: 1 }],
  });
});

test('no-physical-direction', () => {
  tester.run('no-physical-direction', plugin.rules['no-physical-direction'], {
    valid: ['<div className="ms-2 pe-4 text-start start-0" />', "const c = 'mx-auto px-4 lg:ps-[264px]'", '<div style={{ marginInlineStart: 4 }} />'],
    invalid: [
      { code: '<div className="ml-2" />', errors: 1 },
      { code: "const c = 'flex lg:pr-4'", errors: 1 },
      { code: '<p className="text-right" />', errors: 1 },
      { code: '<div className="left-0 top-0" />', errors: 1 },
      { code: '<div style={{ marginLeft: 4 }} />', errors: 1 },
    ],
  });
});
