import { createElement, lazy } from 'react';
import { perm } from '@epms/permissions';
import { registerDocumentPanel } from '../lib/slots';
import { registerEditorPanel } from '../authoring/slots';
import { registerQuizRunner } from '../att/panel';
import { LearningPanel, QuizAction, SummaryTab } from './learning';
import { QuizModal } from './runner';

/** Training and quizzes (M11), code-split. */
export const QuizBuilderPage = lazy(() => import('./pages/QuizBuilderPage').then((m) => ({ default: m.QuizBuilderPage })));

// Document page: "Summary & FAQ" tab (before Versions) and the "Quiz" header action for editors.
registerDocumentPanel({ id: 'trn-summary', area: 'tab', order: 5, labelKey: 'trn.l.tab', component: SummaryTab });
registerDocumentPanel({ id: 'trn-quiz', area: 'action', order: 15, labelKey: 'trn.act.quiz', permission: perm('doc.edit'), component: QuizAction });
// Editor side column: "Learning".
registerEditorPanel({ id: 'learning', area: 'side', order: 30, labelKey: 'trn.l.panel', permission: perm('doc.edit'), component: LearningPanel });
// The acknowledge panel (M10) opens this knowledge check.
registerQuizRunner((props) => createElement(QuizModal, props));
