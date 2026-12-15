import { useQuery } from '@tanstack/react-query';
import { ApiError, api } from '@epms/api-client';
import type { BuilderQuestion, LearningEditor, LearningView, QuizBuilder, QuizStats } from './types';

export const TRN_KEY = ['trn'] as const;

export const builderKey = (documentId: string, versionId?: string | null) => [...TRN_KEY, 'builder', documentId, versionId ?? 'working'] as const;

/** The builder for a document's working version (or `versionId`). */
export function useQuizBuilder(documentId: string | undefined, versionId: string | null | undefined, lang: string) {
  return useQuery<QuizBuilder, ApiError>({
    queryKey: [...builderKey(documentId ?? '', versionId), lang],
    queryFn: ({ signal }) => api.get<QuizBuilder>(`/trn/documents/${documentId}/quiz?lang=${lang}${versionId ? `&version=${versionId}` : ''}`, signal),
    enabled: !!documentId,
  });
}

export function useQuizStats(versionId: string, lang: string, enabled: boolean) {
  return useQuery<QuizStats, ApiError>({
    queryKey: [...TRN_KEY, 'stats', versionId, lang],
    queryFn: ({ signal }) => api.get<QuizStats>(`/trn/versions/${versionId}/quiz/stats?lang=${lang}`, signal),
    enabled,
  });
}

/** Summary & FAQ of the version in force (204 → null when the document has none published). */
export function useDocumentLearning(documentId: string, lang: string, enabled = true) {
  return useQuery<LearningView | null, ApiError>({
    queryKey: [...TRN_KEY, 'learning', documentId, lang],
    queryFn: async ({ signal }) => (await api.get<LearningView | undefined>(`/trn/documents/${documentId}/learning?lang=${lang}`, signal)) ?? null,
    enabled,
  });
}

export function useLearningEditor(versionId: string | undefined) {
  return useQuery<LearningEditor, ApiError>({
    queryKey: [...TRN_KEY, 'learning-edit', versionId],
    queryFn: ({ signal }) => api.get<LearningEditor>(`/trn/versions/${versionId}/learning/edit`, signal),
    enabled: !!versionId,
  });
}

/** A blank question of the type, with the option count the type needs (true/false: True, False). */
export function blankQuestion(type: BuilderQuestion['type'], labels: { optionEn: (n: number) => string; trueEn: string; falseEn: string; trueAr: string; falseAr: string }): BuilderQuestion {
  const options = type === 'tf'
    ? [{ id: null, textEn: labels.trueEn, textAr: labels.trueAr, isCorrect: true }, { id: null, textEn: labels.falseEn, textAr: labels.falseAr, isCorrect: false }]
    : [0, 1, 2].map((i) => ({ id: null, textEn: labels.optionEn(i + 1), textAr: null, isCorrect: i === 0 }));
  return { id: null, type, textEn: '', textAr: null, clauseKey: null, inBank: true, source: 'human', aiModel: null, pending: false, acceptedAt: null, options };
}

/** Changing a question's type keeps what fits: true/false gets exactly two options, single choice keeps one correct option. */
export function retype(q: BuilderQuestion, type: BuilderQuestion['type'], tf: { trueEn: string; falseEn: string; trueAr: string; falseAr: string }): BuilderQuestion {
  if (type === q.type) return q;
  if (type === 'tf') {
    const firstCorrect = q.options.findIndex((o) => o.isCorrect);
    return { ...q, type, options: [
      { id: null, textEn: tf.trueEn, textAr: tf.trueAr, isCorrect: firstCorrect !== 1 },
      { id: null, textEn: tf.falseEn, textAr: tf.falseAr, isCorrect: firstCorrect === 1 },
    ] };
  }
  if (type === 'single') {
    let seen = false;
    return { ...q, type, options: q.options.map((o) => { const keep = o.isCorrect && !seen; if (o.isCorrect) seen = true; return { ...o, isCorrect: keep }; }) };
  }
  return { ...q, type };
}

/** Marks option `index` correct: single and true/false keep exactly one, multiple choice toggles. */
export function markCorrect(q: BuilderQuestion, index: number): BuilderQuestion {
  return { ...q, options: q.options.map((o, i) => (q.type === 'multi' ? (i === index ? { ...o, isCorrect: !o.isCorrect } : o) : { ...o, isCorrect: i === index })) };
}

/** The PUT body of the builder. */
export function toSaveRequest(settings: { passMark: number; attemptsAllowed: number | null; randomize: boolean; drawFromBank: boolean; drawCount: number | null }, questions: BuilderQuestion[], version: number | undefined) {
  return {
    settings: { ...settings, drawCount: settings.drawFromBank ? settings.drawCount : null },
    questions: questions.map((q) => ({
      id: q.id, type: q.type, textEn: q.textEn, textAr: q.textAr, clauseKey: q.clauseKey, inBank: q.inBank,
      options: q.options.map((o) => ({ id: o.id, textEn: o.textEn, textAr: o.textAr, isCorrect: o.isCorrect })),
    })),
    version,
  };
}

/** Field errors of a 422 `quiz_invalid` keyed by question index ("questions[2]" → 2), plus settings. */
export function quizErrors(err: unknown): { settings: string[]; byIndex: Record<number, string[]> } | null {
  if (!(err instanceof ApiError) || err.code !== 'quiz_invalid') return null;
  const byIndex: Record<number, string[]> = {};
  for (const [k, v] of Object.entries(err.fieldErrors)) {
    const m = /^questions\[(\d+)\]$/.exec(k);
    if (m) byIndex[Number(m[1])] = v;
  }
  return { settings: err.fieldErrors.settings ?? [], byIndex };
}

/** Moves one item of a list (the quiz builder's question order, G-M11-2); out-of-range moves return the list unchanged. */
export function moveItem<T>(list: readonly T[], from: number, to: number): T[] {
  if (from === to || from < 0 || to < 0 || from >= list.length || to >= list.length) return [...list];
  const next = [...list];
  const [item] = next.splice(from, 1);
  next.splice(to, 0, item!);
  return next;
}
