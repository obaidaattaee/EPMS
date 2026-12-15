import { useEffect, useState } from 'react';

export type ThemePref = 'light' | 'dark' | 'system';
const KEY = 'epms.theme';
const read = (): ThemePref => { try { const v = localStorage.getItem(KEY); return v === 'dark' || v === 'light' ? v : 'system'; } catch { return 'system'; } };
const systemDark = () => window.matchMedia?.('(prefers-color-scheme: dark)').matches ?? false;
export const resolveTheme = (p: ThemePref) => (p === 'system' ? (systemDark() ? 'dark' : 'light') : p);

/** Same preference key as the tenant app (index.html applies it before first paint). */
export function useTheme() {
  const [pref, setPref] = useState<ThemePref>(read);
  useEffect(() => {
    document.documentElement.classList.toggle('dark', resolveTheme(pref) === 'dark');
    try { localStorage.setItem(KEY, pref); } catch { /* storage blocked */ }
  }, [pref]);
  return { pref, resolved: resolveTheme(pref), setPref };
}
