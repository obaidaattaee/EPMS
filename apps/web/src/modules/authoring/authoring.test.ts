import { describe, expect, it } from 'vitest';
import { structureImportedHtml } from './editor/convert';
import { fileSize, mentionParts, readingMinutes } from './lib';

describe('convert to editable', () => {
  it('turns Word headings into sections and paragraphs into clauses, keeping lists and tables', () => {
    const html = structureImportedHtml('<p>Intro text</p><h1>Purpose</h1><p>Protect data.</p><ul><li>Laptops</li></ul><h2>Scope</h2><p></p><table><tr><td>A</td></tr></table><h3>Sub</h3>', 'Imported');
    const doc = new DOMParser().parseFromString(html, 'text/html').body;
    const sections = [...doc.querySelectorAll('section[data-section]')];
    expect(sections.map((s) => s.querySelector('h1')?.textContent)).toEqual(['Imported', 'Purpose', 'Scope']);
    expect(sections[0]!.querySelector('p[data-clause]')?.textContent).toBe('Intro text');
    expect(sections[1]!.querySelectorAll('p[data-clause]')).toHaveLength(1);
    expect(sections[1]!.querySelector('ul li')?.textContent).toBe('Laptops');
    expect(sections[2]!.querySelector('table')).not.toBeNull();
    expect(sections[2]!.querySelector('h2')?.textContent).toBe('Sub'); // h3 → sub-heading inside the section
    expect(sections[2]!.querySelectorAll('p[data-clause]')).toHaveLength(0); // empty paragraphs are dropped
  });

  it('always yields at least one section', () => {
    expect(structureImportedHtml('', 'Imported')).toContain('<h1>Imported</h1>');
  });
});

describe('mentions', () => {
  const noura = { id: '01a2419a-f2b9-7c9d-94fc-572419feed3d', nameEn: 'Noura Al-Harbi', nameAr: 'نورة الحربي', initials: 'NH', avatarColor: '#15803D' };
  it('splits @{id} tokens into people and text', () => {
    const parts = mentionParts(`Please check @{${noura.id.toUpperCase()}} today @{00000000-0000-0000-0000-000000000000}`, [noura]);
    expect(parts).toEqual([
      { text: 'Please check ' }, { id: noura.id, person: noura }, { text: ' today ' }, { id: '00000000-0000-0000-0000-000000000000', person: null },
    ]);
  });
  it('leaves plain text alone', () => expect(mentionParts('no mentions', [])).toEqual([{ text: 'no mentions' }]));
});

describe('helpers', () => {
  it('reading time uses 200 wpm in English and 180 in Arabic, at least a minute', () => {
    expect(readingMinutes(1284, 'en')).toBe(6);
    expect(readingMinutes(1284, 'ar')).toBe(7);
    expect(readingMinutes(10, 'en')).toBe(1);
  });
  it('formats sizes', () => {
    expect(fileSize(84 * 1024, 'en')).toBe('84 KB');
    expect(fileSize(1.2 * 1024 * 1024, 'en')).toBe('1.2 MB');
  });
});
