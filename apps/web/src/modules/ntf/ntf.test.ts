import { describe, expect, it } from 'vitest';
import { applyFormat, badgeText, inAppPath, insertAt, placeholdersIn, relativeTime, unknownPlaceholders } from './lib';

describe('badgeText', () => {
  it('hides at zero and caps at 9+', () => {
    expect(badgeText(0)).toBeNull();
    expect(badgeText(3)).toBe('3');
    expect(badgeText(9)).toBe('9');
    expect(badgeText(10)).toBe('9+');
  });
});

describe('relativeTime', () => {
  const now = new Date('2026-12-06T12:00:00Z');
  it('picks the largest sensible unit', () => {
    expect(relativeTime('2026-12-06T10:00:00Z', 'en', now)).toBe('2 hours ago');
    expect(relativeTime('2026-12-05T12:00:00Z', 'en', now)).toBe('yesterday');
    expect(relativeTime('2026-11-29T12:00:00Z', 'en', now)).toBe('7 days ago');
    expect(relativeTime('2026-12-06T11:59:30Z', 'en', now)).toBe('30 seconds ago');
  });
  it('speaks Arabic', () => {
    expect(relativeTime('2026-12-06T10:00:00Z', 'ar', now)).toContain('ساعت');
  });
});

describe('inAppPath', () => {
  it('keeps same-origin links in the app and leaves others alone', () => {
    expect(inAppPath('http://nour.localhost:5173/documents/POL-IT-0012/edit#thread-1', 'http://nour.localhost:5173')).toBe('/documents/POL-IT-0012/edit#thread-1');
    expect(inAppPath('/approvals/WT-2291?x=1', 'http://nour.localhost:5173')).toBe('/approvals/WT-2291?x=1');
    expect(inAppPath('https://evil.test/x', 'http://nour.localhost:5173')).toBeNull();
  });
});

describe('placeholders', () => {
  it('lists tokens once and flags the ones the event lacks', () => {
    expect(placeholdersIn('{{a.b}} x {{ c }} {{a.b}}')).toEqual(['a.b', 'c']);
    expect(unknownPlaceholders(['{{document.title}} {{salary}}', '{{due_date}}'], ['document.title', 'due_date'])).toEqual(['salary']);
  });
});

describe('editing helpers', () => {
  it('inserts at the selection', () => {
    expect(insertAt('Hello world', 6, 11, '{{user.first_name}}')).toEqual({ value: 'Hello {{user.first_name}}', caret: 25 });
    expect(insertAt('abc', 99, 99, 'x')).toEqual({ value: 'abcx', caret: 4 });
  });
  it('formats bold, link and list', () => {
    expect(applyFormat('make this bold', 5, 9, 'bold').value).toBe('make **this** bold');
    expect(applyFormat('open', 0, 4, 'link').value).toBe('[open]({{deep_link}})');
    expect(applyFormat('a\nb', 0, 3, 'list').value).toBe('- a\n- b');
    expect(applyFormat('intro', 5, 5, 'list').value).toBe('intro\n- item');
  });
});
