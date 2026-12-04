import { useCallback, useEffect, useState } from 'react';

export type ThemePref = 'light' | 'dark' | 'system';
const KEY = 'epms.theme';

export function storedTheme(): ThemePref {
  try {
    const v = localStorage.getItem(KEY);
    return v === 'dark' || v === 'light' ? v : 'system';
  } catch {
    return 'system';
  }
}

const systemDark = () => window.matchMedia?.('(prefers-color-scheme: dark)').matches ?? false;
export const resolveTheme = (p: ThemePref) => (p === 'system' ? (systemDark() ? 'dark' : 'light') : p);

export function applyTheme(p: ThemePref) {
  document.documentElement.classList.toggle('dark', resolveTheme(p) === 'dark');
  try { localStorage.setItem(KEY, p); } catch { /* storage blocked */ }
}

/** Light / dark / system. index.html applies the stored value before first paint (no flash). */
export function useTheme() {
  const [pref, setPref] = useState<ThemePref>(storedTheme);
  useEffect(() => {
    applyTheme(pref);
    if (pref !== 'system') return;
    const mq = window.matchMedia?.('(prefers-color-scheme: dark)');
    const on = () => applyTheme('system');
    mq?.addEventListener('change', on);
    return () => mq?.removeEventListener('change', on);
  }, [pref]);
  const resolved = resolveTheme(pref);
  const toggle = useCallback(() => setPref(resolveTheme(pref) === 'dark' ? 'light' : 'dark'), [pref]);
  return { pref, resolved, setPref, toggle };
}
