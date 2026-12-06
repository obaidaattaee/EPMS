import { Plugin, PluginKey } from '@tiptap/pm/state';
import { newStableKey } from './keys';

export const stableKeysKey = new PluginKey('epmsStableKeys');
const KEYED = new Set(['section', 'clause']);

/**
 * Every section and clause carries a unique stable key (AUT-02). New nodes get one; a node that duplicates an existing key
 * (split, paste, drag-copy) gets a fresh one, and the node that already had the key before the change keeps it.
 */
export function stableKeysPlugin(): Plugin {
  return new Plugin({
    key: stableKeysKey,
    appendTransaction(trs, oldState, newState) {
      if (!trs.some((t) => t.docChanged)) return null;
      // Positions (mapped into the new doc) of keyed nodes that existed before the change: they win key collisions.
      const owners = new Map<string, number>();
      oldState.doc.descendants((node, pos) => {
        if (!KEYED.has(node.type.name) || !node.attrs.stableKey) return node.type.name === 'section' || node.type.name === 'doc';
        let mapped: number | null = pos;
        for (const t of trs) {
          if (mapped === null) break;
          const r = t.mapping.mapResult(mapped, 1);
          mapped = r.deleted ? null : r.pos;
        }
        if (mapped !== null && !owners.has(node.attrs.stableKey as string)) owners.set(node.attrs.stableKey as string, mapped);
        return node.type.name === 'section';
      });
      const seen = new Set<string>();
      const fixes: { pos: number; key: string }[] = [];
      const firstPass = new Map<string, number>();
      newState.doc.descendants((node, pos) => {
        if (KEYED.has(node.type.name)) {
          const k = node.attrs.stableKey as string | null;
          if (k && !firstPass.has(k)) firstPass.set(k, pos);
          else if (k && owners.get(k) === pos) firstPass.set(k, pos);
        }
        return node.type.name === 'section' || node.type.name === 'doc';
      });
      newState.doc.descendants((node, pos) => {
        if (KEYED.has(node.type.name)) {
          const k = node.attrs.stableKey as string | null;
          if (!k || seen.has(k) || firstPass.get(k) !== pos) fixes.push({ pos, key: newStableKey() });
          else seen.add(k);
        }
        return node.type.name === 'section' || node.type.name === 'doc';
      });
      if (fixes.length === 0) return null;
      const tr = newState.tr;
      for (const f of fixes) tr.setNodeAttribute(f.pos, 'stableKey', f.key);
      return tr.setMeta('addToHistory', false);
    },
  });
}
