import { useCallback, useEffect, useRef, useState, useSyncExternalStore } from 'react';
import { api, OpApiError } from './api';

/** Tiny query cache: keyed GETs, shared between components, invalidated after mutations (no extra dependency for the console). */
type Entry = { data?: unknown; error?: OpApiError; loading: boolean; at: number; promise?: Promise<void> };
const cache = new Map<string, Entry>();
const listeners = new Set<() => void>();
let version = 0;
const emit = () => { version++; listeners.forEach((l) => l()); };
const subscribe = (l: () => void) => { listeners.add(l); return () => { listeners.delete(l); }; };

function load(path: string) {
  const prev = cache.get(path);
  if (prev?.promise) return prev.promise;
  const entry: Entry = { ...(prev ?? {}), loading: true, at: Date.now() };
  entry.promise = api.get<unknown>(path)
    .then((data) => { cache.set(path, { data, loading: false, at: Date.now() }); })
    .catch((e: unknown) => {
      const error = e instanceof OpApiError ? e : new OpApiError(0, { code: 'network' });
      cache.set(path, { data: prev?.data, error, loading: false, at: Date.now() });
    })
    .finally(emit);
  cache.set(path, entry);
  emit();
  return entry.promise;
}

/** Re-fetches every cached path that starts with one of the prefixes (all when none given). */
export function invalidate(...prefixes: string[]) {
  for (const key of [...cache.keys()])
    if (prefixes.length === 0 || prefixes.some((p) => key.startsWith(p))) { cache.delete(key); void load(key); }
}

export const resetQueries = () => { cache.clear(); emit(); };

export interface QueryResult<T> { data: T | undefined; error: OpApiError | undefined; loading: boolean; refetch: () => void }

export function useQuery<T>(path: string | null, opts: { refetchMs?: number } = {}): QueryResult<T> {
  useSyncExternalStore(subscribe, () => version);
  useEffect(() => { if (path && !cache.has(path)) void load(path); }, [path]);
  const refetchMs = opts.refetchMs;
  useEffect(() => {
    if (!path || !refetchMs) return;
    const h = setInterval(() => { cache.delete(path); void load(path); }, refetchMs);
    return () => clearInterval(h);
  }, [path, refetchMs]);
  const e = path ? cache.get(path) : undefined;
  const refetch = useCallback(() => { if (path) { cache.delete(path); void load(path); } }, [path]);
  return { data: e?.data as T | undefined, error: e?.error, loading: !!path && (!e || (e.loading && e.data === undefined)), refetch };
}

/** Mutation helper with a busy flag; errors are rethrown for the caller's toast. */
export function useMutation<A extends unknown[], R>(fn: (...args: A) => Promise<R>) {
  const [busy, setBusy] = useState(false);
  const live = useRef(true);
  useEffect(() => () => { live.current = false; }, []);
  const run = useCallback(async (...args: A) => {
    setBusy(true);
    try { return await fn(...args); } finally { if (live.current) setBusy(false); }
  }, [fn]);
  return { run, busy };
}
