import { useEffect, useRef, useState } from 'react';
import { HocuspocusProvider } from '@hocuspocus/provider';
import { IndexeddbPersistence } from 'y-indexeddb';
import { DRAFT_SAVED_EVENT } from '../slots';
import * as Y from 'yjs';
import { api } from '@epms/api-client';
import { collabSocketUrl } from '../lib';
import type { CollabToken, EditorView } from '../types';

export type SaveState = 'connecting' | 'saving' | 'saved' | 'offline' | 'reconnected';
export interface Peer { clientId: number; userId: string; name: string; color: string; initials: string }
export interface CollabUser { id: string; name: string; initials: string; color: string }

export interface Collab {
  doc: Y.Doc;
  provider: HocuspocusProvider;
  /** The server has sent its state (or the local copy is loaded while offline): the editor can render. */
  ready: boolean;
  state: SaveState;
  savedAt: Date | null;
  peers: Peer[];
  /** Ask the server to store now; resolves when it confirms (Ctrl/Cmd+S). */
  saveNow: () => Promise<void>;
}

/**
 * Co-authoring session for one variant (AUT-04): Hocuspocus over `/collab` with a short-lived token from the API, plus a
 * y-indexeddb copy so edits made offline (or before a crash) are kept and merged on reconnect. The local copy is keyed by the
 * variant's collab epoch: a copy from an older, discarded Yjs history is never merged into a rebuilt one.
 */
export function useCollab(view: EditorView | undefined, user: CollabUser, enabled: boolean): Collab | null {
  const variantId = view?.variant.id;
  const epoch = view?.variant.collabEpoch ?? 1;
  const collabUrl = view?.collabUrl ?? '/collab';
  const documentName = view?.collabDocument ?? '';
  const [ready, setReady] = useState(false);
  const [state, setState] = useState<SaveState>('connecting');
  const [savedAt, setSavedAt] = useState<Date | null>(view?.variant.savedAt ? new Date(view.variant.savedAt) : null);
  // Slot panels (e.g. M05 change markers) refresh on this window event; the server stores the draft within its debounce after it fires.
  useEffect(() => { if (savedAt) window.dispatchEvent(new CustomEvent(DRAFT_SAVED_EVENT, { detail: { at: savedAt } })); }, [savedAt]);
  const [peers, setPeers] = useState<Peer[]>([]);
  const wasOffline = useRef(false);
  const saveWaiters = useRef<(() => void)[]>([]);
  const userRef = useRef(user);
  userRef.current = user;

  // Created inside an effect (not a memo) so React's mount → unmount → mount check never leaves a destroyed provider behind.
  const [session, setSession] = useState<{ doc: Y.Doc; provider: HocuspocusProvider; local: IndexeddbPersistence } | null>(null);
  useEffect(() => {
    if (!enabled || !variantId || !documentName) return undefined;
    const doc = new Y.Doc();
    const provider = new HocuspocusProvider({
      url: collabSocketUrl(collabUrl),
      name: documentName, // the token is bound to it
      document: doc,
      token: async () => {
        const tok = await api.post<CollabToken>(`/aut/variants/${variantId}/collab-token`);
        return tok.token;
      },
    });
    const local = new IndexeddbPersistence(`epms:${variantId}:e${epoch}`, doc);
    setSession({ doc, provider, local });
    return () => {
      setSession(null);
      provider.destroy();
      void local.destroy();
      doc.destroy();
    };
  }, [enabled, variantId, epoch, collabUrl, documentName]);

  useEffect(() => {
    if (!session) return undefined;
    const { provider, local } = session;
    let localLoaded = false;
    const onSynced = () => setReady(true);
    const onStatus = ({ status }: { status: string }) => {
      if (status === 'connected') {
        if (wasOffline.current) { setState('reconnected'); setTimeout(() => setState((s) => (s === 'reconnected' ? 'saved' : s)), 4000); }
        else setState(provider.hasUnsyncedChanges ? 'saving' : 'saved');
        wasOffline.current = false;
      } else if (status === 'disconnected') {
        wasOffline.current = true;
        setState('offline');
        if (localLoaded) setReady(true); // keep editing the local copy
      }
    };
    const onUnsynced = ({ number }: { number: number }) => queueMicrotask(() => {
      if (wasOffline.current) return;
      if (number > 0) setState('saving');
      else { setState('saved'); setSavedAt(new Date()); }
    });
    const onStateless = ({ payload }: { payload: string }) => {
      try {
        const msg = JSON.parse(payload) as { type?: string; at?: string };
        if (msg.type === 'saved') { setSavedAt(msg.at ? new Date(msg.at) : new Date()); saveWaiters.current.splice(0).forEach((r) => r()); }
      } catch { /* not ours */ }
    };
    // Deferred: the caret plugin sets awareness while the editor is created inside a render.
    const onAwareness = () => queueMicrotask(readPeers);
    const readPeers = () => {
      const list: Peer[] = [];
      provider.awareness?.getStates().forEach((s, clientId) => {
        const u = (s as { user?: { id?: string; name?: string; color?: string; initials?: string } }).user;
        if (u?.id && clientId !== provider.awareness?.clientID) list.push({ clientId, userId: u.id, name: u.name ?? '', color: u.color ?? '#0f766e', initials: u.initials ?? '' });
      });
      setPeers(list);
    };
    if (local.synced) localLoaded = true;
    else local.once('synced', () => { localLoaded = true; if (wasOffline.current) setReady(true); });
    provider.on('synced', onSynced);
    if (provider.isSynced) setReady(true);
    provider.on('status', onStatus);
    provider.on('unsyncedChanges', onUnsynced);
    provider.on('stateless', onStateless);
    provider.awareness?.on('change', onAwareness);
    // While the server can't be reached at all, show the local copy after a short wait instead of a spinner.
    const offlineFallback = setTimeout(() => { if (!provider.isSynced && localLoaded) { wasOffline.current = true; setState('offline'); setReady(true); } }, 4000);
    const onOffline = () => { wasOffline.current = true; setState('offline'); };
    // The socket may have survived a short outage; if so there is no new "connected" status to wait for.
    const onOnline = () => { if (provider.configuration.websocketProvider.status === 'connected') onStatus({ status: 'connected' }); };
    window.addEventListener('offline', onOffline);
    window.addEventListener('online', onOnline);
    return () => {
      clearTimeout(offlineFallback);
      window.removeEventListener('offline', onOffline);
      window.removeEventListener('online', onOnline);
      provider.awareness?.off('change', onAwareness);
      provider.off('synced', onSynced);
      provider.off('status', onStatus);
      provider.off('unsyncedChanges', onUnsynced);
      provider.off('stateless', onStateless);
      setReady(false);
      setPeers([]);
    };
  }, [session]);

  // Presence: who I am, for the others' avatar stack and cursor labels.
  useEffect(() => {
    session?.provider.setAwarenessField('user', { id: user.id, name: user.name, color: user.color, initials: user.initials });
  }, [session, user.id, user.name, user.color, user.initials]);

  if (!session) return null;
  return {
    doc: session.doc, provider: session.provider, ready, state, savedAt, peers,
    saveNow: () => new Promise<void>((resolve) => {
      saveWaiters.current.push(resolve);
      session.provider.sendStateless(JSON.stringify({ type: 'save' }));
      setTimeout(resolve, 5000); // never hang the shortcut
    }),
  };
}
