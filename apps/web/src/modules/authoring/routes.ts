import { lazy, type ComponentType } from 'react';
import { perm } from '@epms/permissions';
import { registerDocumentPanel } from '../lib/slots';
import { AuthoringAction } from './actions';

/** Authoring screens (M04), code-split. */
export const NewDocumentPage = lazy(() => import('./pages/NewDocumentPage').then((m) => ({ default: m.NewDocumentPage })));
export const EditorPage = lazy(() => import('./pages/EditorPage').then((m) => ({ default: m.EditorPage })));

/** `/$page` screens owned by authoring. */
export const autPages: Record<string, ComponentType> = {
  'doc-templates': lazy(() => import('./pages/TemplatesPage').then((m) => ({ default: m.TemplatesPage }))),
};

registerDocumentPanel({ id: 'aut-action', area: 'action', order: 10, labelKey: 'aut.act.newVersion', permission: perm('doc.edit'), component: AuthoringAction });
