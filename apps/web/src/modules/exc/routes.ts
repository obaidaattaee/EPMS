import { lazy, type ComponentType } from 'react';
import { perm } from '@epms/permissions';
import { registerDocumentPanel } from '../lib/slots';
import { RequestExceptionAction } from './action';

/** `/$page` screens owned by the exceptions module (M14), code-split. The detail page has its own route (`/exceptions/$code`). */
export const excPages: Record<string, ComponentType> = {
  exceptions: lazy(() => import('./pages/ExceptionsPage').then((m) => ({ default: m.ExceptionsPage }))),
  'exception-rules': lazy(() => import('./pages/ExceptionRulesPage').then((m) => ({ default: m.ExceptionRulesPage }))),
};

export const ExceptionPage = lazy(() => import('./pages/ExceptionPage').then((m) => ({ default: m.ExceptionPage })));

// Document page header: Request exception (published documents, exc.request).
registerDocumentPanel({ id: 'exc-request', area: 'action', order: 40, labelKey: 'exc.mine.new', permission: perm('exc.request'), flag: 'exceptions', component: RequestExceptionAction });
