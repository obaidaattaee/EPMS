import { render } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { Highlighted } from './highlight';
import { qs, statusFromSearch } from './lib';
import { allDocumentPanels, documentPanels, registerDocumentPanel } from './slots';
import { pageKeyForPath } from '../../shell/nav';

describe('Highlighted', () => {
  it('renders <mark> segments as elements and decodes the server-encoded text', () => {
    const { container } = render(<p><Highlighted html={'Use of &lt;b&gt; &amp; <mark>MFA</mark> on <mark>all</mark> systems'} /></p>);
    expect(container.querySelectorAll('mark')).toHaveLength(2);
    expect(container.querySelector('mark')?.textContent).toBe('MFA');
    expect(container.textContent).toBe('Use of <b> & MFA on all systems');
    expect(container.querySelector('b')).toBeNull(); // encoded markup stays text
  });

  it('never executes markup smuggled into a highlight', () => {
    const { container } = render(<p><Highlighted html={'<mark>&lt;img src=x onerror=alert(1)&gt;</mark><img src=x>'} /></p>);
    expect(container.querySelector('img')).toBeNull();
    expect(container.textContent).toContain('<img src=x onerror=alert(1)>');
  });

  it('keeps Arabic text intact around highlights', () => {
    const { container } = render(<p><Highlighted html={'<mark>سياسة</mark> الاستخدام المقبول'} /></p>);
    expect(container.textContent).toBe('سياسة الاستخدام المقبول');
  });
});

describe('qs', () => {
  it('skips empty values and repeats arrays', () => {
    expect(qs({ q: 'it', type: ['POL', 'STD'], empty: '', no: false, nil: null, n: 2, yes: true })).toBe('?q=it&type=POL&type=STD&n=2&yes=true');
    expect(qs({ a: undefined })).toBe('');
  });
  it('encodes Arabic and reserved characters', () => {
    expect(qs({ q: 'أمن & خصوصية' })).toBe(`?q=${new URLSearchParams({ q: 'أمن & خصوصية' }).toString().slice(2)}`);
  });
});

describe('pageKeyForPath', () => {
  it('maps a document page to the library item and keeps other pages', () => {
    expect(pageKeyForPath('/documents/POL-IT-0012')).toBe('document');
    expect(pageKeyForPath('/documents')).toBe('documents');
    expect(pageKeyForPath('/documents/import')).toBe('documents');
    expect(pageKeyForPath('/library')).toBe('library');
  });
});

describe('document panel registry', () => {
  const Dummy = () => null;
  it('orders by order then id, filters by area and replaces by id', () => {
    registerDocumentPanel({ id: 'z-tab', area: 'tab', order: 20, labelKey: 'x', component: Dummy });
    registerDocumentPanel({ id: 'a-tab', area: 'tab', order: 20, labelKey: 'x', component: Dummy });
    registerDocumentPanel({ id: 'first', area: 'tab', order: 1, labelKey: 'x', component: Dummy });
    registerDocumentPanel({ id: 'side', area: 'side', order: 5, labelKey: 'x', component: Dummy });
    expect(documentPanels('tab').map((p) => p.id)).toEqual(['first', 'a-tab', 'z-tab']);
    expect(documentPanels('side').map((p) => p.id)).toContain('side');
    const before = allDocumentPanels();
    registerDocumentPanel({ id: 'first', area: 'tab', order: 99, labelKey: 'y', component: Dummy });
    expect(allDocumentPanels()).not.toBe(before); // new snapshot after a change
    expect(documentPanels('tab').map((p) => p.id)).toEqual(['a-tab', 'z-tab', 'first']);
    expect(allDocumentPanels()).toBe(allDocumentPanels()); // stable between changes
  });
});

describe('statusFromSearch (FS-M17-3)', () => {
  it('reads a lifecycle status from ?status= including underscored ones', () => {
    expect(statusFromSearch({ status: 'published' })).toBe('published');
    expect(statusFromSearch({ status: 'in_review' })).toBe('in_review');
    expect(statusFromSearch({ status: 'under_revision' })).toBe('under_revision');
  });
  it('ignores unknown or missing values', () => {
    expect(statusFromSearch({})).toBe('');
    expect(statusFromSearch({ status: 'bogus' })).toBe('');
    expect(statusFromSearch({ status: 3 })).toBe('');
  });
});


describe('document page URL state (G-M12-2, G-M12-3)', () => {
  it('keeps a valid tab and content language, drops anything else', async () => {
    const { documentSearch } = await import('./routes');
    expect(documentSearch({ tab: 'versions', lang: 'ar' })).toEqual({ tab: 'versions', lang: 'ar' });
    expect(documentSearch({ tab: 'content', lang: 'fr' })).toEqual({});
    expect(documentSearch({ tab: '<script>', lang: 1 })).toEqual({});
  });
});

describe('documents list markers (G-M13-5)', () => {
  it('marks reviews due within 30 days and colours attestation completion', async () => {
    const { attestTone, reviewDueSoon } = await import('./lib');
    const today = new Date('2026-12-16T09:00:00');
    expect(reviewDueSoon('2026-12-20', today)).toBe(true);
    expect(reviewDueSoon('2027-01-10', today)).toBe(true);
    expect(reviewDueSoon('2027-02-20', today)).toBe(false);
    expect(reviewDueSoon('2026-12-01', today)).toBe(false); // overdue is its own flag
    expect([attestTone(40), attestTone(70), attestTone(90)]).toEqual(['c-danger', 'c-warning', 'c-success']);
  });
});

describe('library export (G-M12-7)', () => {
  it('writes CSV with a BOM, quoting and formula-injection guard', async () => {
    const { toCsv } = await import('./lib');
    const csv = toCsv(['ID', 'Title'], [['POL-1', 'Acceptable, "use"'], ['=CMD()', 'سياسة']]);
    expect(csv.startsWith('﻿')).toBe(true);
    expect(csv).toContain('POL-1,"Acceptable, ""use"""');
    expect(csv).toContain("'=CMD(),سياسة");
  });
});
