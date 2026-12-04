// Local ESLint rules shared by every EPMS frontend package (M00-US-07, M00-US-16).
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, resolve } from 'node:path';

const here = dirname(fileURLToPath(import.meta.url));
const templates = JSON.parse(readFileSync(resolve(here, '../../permissions/role-templates.json'), 'utf8'));
const ROLE_KEYS = new Set(Object.keys(templates.templates));

// Tailwind utilities and CSS values that hard-code a physical side. Logical ones (ms-, me-, ps-, pe-, start-, end-, text-start…) are fine.
const PHYSICAL_CLASS = /(^|[\s:"'`!])-?(m[lr]|p[lr]|left|right|rounded-[lr]|rounded-[tb][lr]|border-[lr]|scroll-m[lr]|scroll-p[lr])-[\w[\].\/%-]+|(^|[\s:"'`!])(text-left|text-right|float-left|float-right|clear-left|clear-right|border-[lr])(?=$|[\s"'`])/;
const PHYSICAL_STYLE_KEYS = new Set(['marginLeft', 'marginRight', 'paddingLeft', 'paddingRight', 'left', 'right', 'borderLeft', 'borderRight', 'borderLeftWidth', 'borderRightWidth', 'borderTopLeftRadius', 'borderTopRightRadius', 'borderBottomLeftRadius', 'borderBottomRightRadius']);

function stringValue(node) {
  if (node.type === 'Literal' && typeof node.value === 'string') return node.value;
  if (node.type === 'TemplateLiteral') return node.quasis.map((q) => q.value.cooked ?? '').join(' ');
  return null;
}

const noRoleChecks = {
  meta: { type: 'problem', docs: { description: 'Access is decided by permissions, never by role keys (SDC-23).' }, schema: [], messages: { role: 'Role key "{{role}}" used in code. Check a permission instead (SDC-23).' } },
  create(context) {
    return {
      Literal(node) {
        if (typeof node.value === 'string' && ROLE_KEYS.has(node.value)) context.report({ node, messageId: 'role', data: { role: node.value } });
      },
      TemplateElement(node) {
        const v = node.value.cooked ?? '';
        if (ROLE_KEYS.has(v.trim())) context.report({ node, messageId: 'role', data: { role: v.trim() } });
      },
    };
  },
};

const noPhysicalDirection = {
  meta: { type: 'problem', docs: { description: 'Use logical direction utilities so RTL mirrors automatically.' }, schema: [], messages: { cls: 'Physical direction utility in "{{text}}". Use ms-/me-/ps-/pe-/start-/end-/text-start/text-end.', style: 'Physical style property "{{key}}". Use marginInlineStart, insetInlineEnd, etc.' } },
  create(context) {
    const check = (node) => {
      const v = stringValue(node);
      if (v && PHYSICAL_CLASS.test(v)) context.report({ node, messageId: 'cls', data: { text: v.length > 60 ? `${v.slice(0, 57)}…` : v } });
    };
    return {
      Literal: check,
      TemplateLiteral: check,
      'JSXAttribute[name.name="style"] Property'(node) {
        const key = node.key.type === 'Identifier' ? node.key.name : node.key.value;
        if (PHYSICAL_STYLE_KEYS.has(key)) context.report({ node, messageId: 'style', data: { key } });
        if (key === 'textAlign' && node.value.type === 'Literal' && (node.value.value === 'left' || node.value.value === 'right'))
          context.report({ node, messageId: 'style', data: { key: `textAlign: ${node.value.value}` } });
      },
    };
  },
};

export default { meta: { name: 'eslint-plugin-epms' }, rules: { 'no-role-checks': noRoleChecks, 'no-physical-direction': noPhysicalDirection } };
export { ROLE_KEYS, PHYSICAL_CLASS };
