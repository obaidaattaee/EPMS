import { describe, expect, it } from 'vitest';
import { heatFill, heatInk, hexA, pctOf, tint } from './lib';
import { evaluate } from '@epms/permissions';
import { CONTROL_SEARCH_RULE, controlLabel } from './search';

describe('M15 coverage helpers', () => {
  it('turns a hex colour into rgba with a clamped alpha', () => {
    expect(hexA('#00869B', 0.5)).toBe('rgba(0,134,155,0.500)');
    expect(hexA('DB3030', 2)).toBe('rgba(219,48,48,1.000)');
    expect(hexA('#000000', -1)).toBe('rgba(0,0,0,0.000)');
  });

  it('mixes opaque tints with white', () => {
    expect(tint('#00869B', 1)).toBe('rgb(0,134,155)');
    expect(tint('#00869B', 0)).toBe('rgb(255,255,255)');
    expect(tint('#000000', 0.5)).toBe('rgb(128,128,128)');
  });

  it('colours heat cells red below 40, amber to 69, teal from 70 and deep teal from 85', () => {
    const hue = (v: number) => { const [r = 0, g = 0, b = 0] = /rgb\((\d+),(\d+),(\d+)\)/.exec(heatFill(v))!.slice(1).map(Number); return b > r ? 'teal' : g - b > 40 ? 'amber' : 'red'; };
    expect([0, 39, 40, 69, 70, 84, 85, 100].map(hue)).toEqual(['red', 'red', 'amber', 'amber', 'teal', 'teal', 'teal', 'teal']);
    expect(heatFill(100)).not.toBe(heatFill(85));
  });

  it('keeps AA contrast: navy text on tints, white only on deep teal', () => {
    expect(heatInk(84)).toBe('#14213D');
    expect(heatInk(85)).toBe('#fff');
    const lum = (rgb: string) => { const c = /rgb\((\d+),(\d+),(\d+)\)/.exec(rgb)!.slice(1).map((x) => { const s = Number(x) / 255; return s <= 0.03928 ? s / 12.92 : ((s + 0.055) / 1.055) ** 2.4; }); const [r = 0, g = 0, b = 0] = c; return 0.2126 * r + 0.7152 * g + 0.0722 * b; };
    const navy = lum('rgb(20,33,61)'); const white = 1;
    for (let v = 0; v <= 100; v++) {
      const bg = lum(heatFill(v)); const ink = v >= 85 ? white : navy;
      const ratio = (Math.max(bg, ink) + 0.05) / (Math.min(bg, ink) + 0.05);
      expect(ratio, `cell ${v}%`).toBeGreaterThanOrEqual(4.5);
    }
  });

  it('rounds the mapped share and never divides by zero', () => {
    expect(pctOf(39, 54)).toBe(72);
    expect(pctOf(1, 3)).toBe(33);
    expect(pctOf(3, 0)).toBe(0);
  });
});

describe('controls in global search (G-M15-1)', () => {
  it('labels a control with code, title in the UI language and framework', () => {
    const c = { code: 'A.8.24', titleEn: 'Use of cryptography', titleAr: 'استخدام التشفير', frameworkShort: 'ISO 27001' };
    expect(controlLabel(c, 'en')).toBe('A.8.24 · Use of cryptography (ISO 27001)');
    expect(controlLabel(c, 'ar')).toBe('A.8.24 · استخدام التشفير (ISO 27001)');
    expect(controlLabel({ ...c, titleAr: null }, 'ar')).toBe('A.8.24 · Use of cryptography (ISO 27001)');
  });
  it('is offered to the people who can open control pages', () => {
    expect(evaluate({ 'cmp.manage_mapping': ['view'] }, CONTROL_SEARCH_RULE)).toBe(true);
    expect(evaluate({ 'cmp.manage_mapping': ['own_docs'] }, CONTROL_SEARCH_RULE)).toBe(false);
    expect(evaluate({ 'doc.view_published': ['all'] }, CONTROL_SEARCH_RULE)).toBe(false);
  });
});
