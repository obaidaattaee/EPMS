import { useSyncExternalStore, type ComponentType } from 'react';

/**
 * What the document page shares with panels that follow the reading (M10 acknowledge panel, M21 mobile): the content language shown, and
 * attachment opens. Other modules subscribe; the library module stays unaware of attestation.
 */
type Lang = 'en' | 'ar';
const languages = new Map<string, Lang>();
const langListeners = new Set<() => void>();
const openListeners = new Set<(code: string, fileId: string) => void>();

export function setReadingLanguage(code: string, lang: Lang) {
  if (languages.get(code) === lang) return;
  languages.set(code, lang);
  langListeners.forEach((l) => l());
}

export function useReadingLanguage(code: string, fallback: Lang): Lang {
  return useSyncExternalStore(
    (cb) => { langListeners.add(cb); return () => langListeners.delete(cb); },
    () => languages.get(code) ?? fallback,
  );
}

export function emitAttachmentOpened(code: string, fileId: string) {
  openListeners.forEach((l) => l(code, fileId));
}

export function onAttachmentOpened(listener: (code: string, fileId: string) => void): () => void {
  openListeners.add(listener);
  return () => openListeners.delete(listener);
}

/** A badge shown on each attachment row (M10: "Opened" / "Not opened"). One provider; the latest registration wins. */
export type AttachmentBadge = ComponentType<{ documentId: string; fileId: string }>;
let badge: AttachmentBadge | null = null;
export function registerAttachmentBadge(component: AttachmentBadge) { badge = component; }
export const attachmentBadge = () => badge;
