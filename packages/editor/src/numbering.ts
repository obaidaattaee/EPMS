/**
 * The content model's numbering and projection (M04 §5.3), the TypeScript twin of ContentModel.Project in
 * Epms.Modules.Authoring. Section n = index among sections; clause n.m = index among the clauses directly in section n.
 * Rows skip duplicate or missing keys; a section without a stable key uses `s{n}`. Both sides run test-vectors/numbering.json.
 */
export interface JsonNode {
  type?: string;
  attrs?: Record<string, unknown>;
  content?: JsonNode[];
  text?: string;
  marks?: { type: string; attrs?: Record<string, unknown> }[];
}

export interface ClauseRow {
  key: string;
  number: string;
  heading: boolean;
  section: string;
  text: string;
}

const str = (v: unknown): string | undefined => (typeof v === 'string' && v.length > 0 ? v : undefined);

export function plainText(node: JsonNode | undefined): string {
  if (!node) return '';
  if (node.type === 'text') return node.text ?? '';
  if (node.type === 'hardBreak') return ' ';
  let out = '';
  for (const c of node.content ?? []) {
    const t = plainText(c);
    const block = c.type !== 'text' && c.type !== 'hardBreak' && c.type !== 'footnote';
    if (out.length > 0 && block && t.length > 0) out += ' ';
    out += t;
  }
  return out;
}

export function project(doc: JsonNode): ClauseRow[] {
  const rows: ClauseRow[] = [];
  const seen = new Set<string>();
  let n = 0;
  for (const section of (doc.content ?? []).filter((x) => x.type === 'section')) {
    n++;
    const sectionKey = str(section.attrs?.key) ?? '';
    const stable = str(section.attrs?.stableKey) ?? `s${n}`;
    const title = (section.content ?? []).find((c) => c.type === 'heading');
    if (!seen.has(stable)) {
      seen.add(stable);
      rows.push({ key: stable, number: String(n), heading: true, section: sectionKey, text: plainText(title).trim() });
    }
    let m = 0;
    for (const clause of (section.content ?? []).filter((c) => c.type === 'clause')) {
      m++;
      const key = str(clause.attrs?.stableKey);
      if (!key || seen.has(key)) continue;
      seen.add(key);
      rows.push({ key, number: `${n}.${m}`, heading: false, section: sectionKey, text: plainText(clause).trim() });
    }
  }
  return rows;
}

/** Stable keys used more than once (sections and the clauses directly in them share one key space). */
export function duplicateKeys(doc: JsonNode): string[] {
  const count = new Map<string, number>();
  const add = (k: string | undefined) => k && count.set(k, (count.get(k) ?? 0) + 1);
  for (const s of (doc.content ?? []).filter((x) => x.type === 'section')) {
    add(str(s.attrs?.stableKey));
    for (const c of (s.content ?? []).filter((x) => x.type === 'clause')) add(str(c.attrs?.stableKey));
  }
  return [...count].filter(([, v]) => v > 1).map(([k]) => k);
}

export interface SectionInfo {
  key: string;
  stableKey: string;
  mandatory: boolean;
  title: string;
  number: number;
}

export function sections(doc: JsonNode): SectionInfo[] {
  return (doc.content ?? [])
    .filter((x) => x.type === 'section')
    .map((s, i) => ({
      key: str(s.attrs?.key) ?? '',
      stableKey: str(s.attrs?.stableKey) ?? `s${i + 1}`,
      mandatory: s.attrs?.mandatory === true,
      title: plainText((s.content ?? []).find((c) => c.type === 'heading')).trim(),
      number: i + 1,
    }));
}

/** Mandatory section keys of `before` that `after` no longer has (AUT-03). */
export function removedMandatorySections(before: JsonNode, after: JsonNode): string[] {
  const now = new Set(sections(after).map((s) => s.key));
  return sections(before).filter((s) => s.mandatory && !now.has(s.key)).map((s) => s.key);
}

export function hasUnresolvedAiSuggestions(doc: JsonNode): boolean {
  return (doc.content ?? []).some((s) => (s.content ?? []).some((c) => c.type === 'clause' && c.attrs?.aiSuggested === true));
}

export function wordCount(doc: JsonNode): number {
  return plainText(doc).split(/\s+/u).filter(Boolean).length;
}
