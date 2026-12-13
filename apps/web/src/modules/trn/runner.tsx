import { useEffect, useMemo, useState } from 'react';
import { BadgeCheck, CircleCheck, CircleX, Languages, ListChecks, RotateCw } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { ApiError, api } from '@epms/api-client';
import { Button, Callout, Modal, ScreenState, Skeleton, cn } from '@epms/ui';
import { useApiErrorToast } from '../iam/lib';
import type { AttemptResult, AttemptStart } from './types';

export interface QuizModalProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  versionId: string;
  /** Content language of the questions (the reader's language toggle). */
  lang: 'en' | 'ar';
  /** Editors try the quiz without it counting (M11 §6). */
  preview?: boolean;
  /** "Continue to acknowledge" after a pass. */
  onPassed?: () => void;
  /** "Review the document" after a failure with attempts left. */
  onReview?: () => void;
}

type View =
  | { kind: 'loading' }
  | { kind: 'error'; error: ApiError | null }
  | { kind: 'questions'; attempt: AttemptStart }
  | { kind: 'result'; attempt: AttemptStart; result: AttemptResult }
  | { kind: 'final' }
  | { kind: 'passed' };

/**
 * Knowledge check (M11 §7.2): serves the questions without answers, submits once (Idempotency-Key per attempt), then shows the result:
 * passed → continue to acknowledge; failed with attempts left → try again; failed final → the owner has been notified.
 */
export function QuizModal({ open, onOpenChange, versionId, lang, preview = false, onPassed, onReview }: QuizModalProps) {
  const { t } = useTranslation();
  const onError = useApiErrorToast();
  const [view, setView] = useState<View>({ kind: 'loading' });
  const [answers, setAnswers] = useState<Record<string, string[]>>({});
  const [busy, setBusy] = useState(false);
  const [submitKey, setSubmitKey] = useState('');
  const [round, setRound] = useState(0);

  useEffect(() => {
    if (!open) return;
    let cancelled = false;
    setView({ kind: 'loading' });
    setAnswers({});
    api.post<AttemptStart>(`/trn/versions/${versionId}/attempts`, { preview, language: lang })
      .then((a) => { if (!cancelled) { setView({ kind: 'questions', attempt: a }); setSubmitKey(crypto.randomUUID()); } })
      .catch((e: unknown) => {
        if (cancelled) return;
        if (e instanceof ApiError && e.code === 'no_attempts_left') setView({ kind: 'final' });
        else if (e instanceof ApiError && e.code === 'quiz_already_passed') setView({ kind: 'passed' });
        else setView({ kind: 'error', error: e instanceof ApiError ? e : null });
      });
    return () => { cancelled = true; };
  }, [open, versionId, lang, preview, round]);

  const attempt = view.kind === 'questions' || view.kind === 'result' ? view.attempt : null;
  const complete = !!attempt && attempt.questions.every((q) => (answers[q.id]?.length ?? 0) > 0);

  const submit = async () => {
    if (view.kind !== 'questions') return;
    setBusy(true);
    try {
      const result = await api.post<AttemptResult>(`/trn/attempts/${view.attempt.attemptId}/submit`, { answers }, submitKey);
      setView({ kind: 'result', attempt: view.attempt, result });
    } catch (e) {
      if (e instanceof ApiError && e.code === 'no_attempts_left') setView({ kind: 'final' });
      else onError(e);
    } finally { setBusy(false); }
  };

  const subtitle = attempt
    ? [
      t('trn.r.count', { count: attempt.questions.length }),
      t('trn.r.mark', { mark: attempt.passMark }),
      attempt.preview ? t('trn.r.preview') : attempt.attemptsLeft == null ? t('trn.r.unlimited') : t('trn.r.left', { count: attempt.attemptsLeft }),
    ].join(' · ')
    : undefined;

  const close = () => onOpenChange(false);
  let footer: React.ReactNode = null;
  if (view.kind === 'questions') {
    footer = <>
      <Button variant="ghost" onClick={close}>{t('common.cancel')}</Button>
      <Button variant="primary" disabled={!complete} loading={busy} onClick={() => void submit()} data-testid="quiz-submit">{t('trn.r.submit')}</Button>
    </>;
  } else if (view.kind === 'result') {
    const r = view.result;
    footer = r.passed || r.preview
      ? <Button variant="primary" icon={r.passed && !r.preview ? <BadgeCheck /> : undefined} onClick={() => (r.preview || !onPassed ? close() : onPassed())} data-testid="quiz-continue">
        {r.preview || !onPassed ? t('hdr.close') : t('trn.r.continue')}
      </Button>
      : r.final
        ? <Button variant="ghost" onClick={close} data-testid="quiz-close">{t('hdr.close')}</Button>
        : <>
          <Button variant="secondary" onClick={() => { close(); onReview?.(); }} data-testid="quiz-review">{t('trn.r.reviewDoc')}</Button>
          <Button variant="primary" icon={<RotateCw />} onClick={() => setRound((n) => n + 1)} data-testid="quiz-retry">{t('trn.r.retry')}</Button>
        </>;
  } else if (view.kind === 'final' || view.kind === 'error') {
    footer = <Button variant="ghost" onClick={close}>{t('hdr.close')}</Button>;
  } else if (view.kind === 'passed') {
    footer = <Button variant="primary" icon={<BadgeCheck />} onClick={() => (onPassed ? onPassed() : close())}>{onPassed ? t('trn.r.continue') : t('hdr.close')}</Button>;
  }

  return (
    <Modal open={open} onOpenChange={onOpenChange} size="lg" closeLabel={t('hdr.close')}
      title={<span className="flex items-center gap-3"><span className="tile t-violet" aria-hidden><ListChecks className="ic" /></span><span>{t('trn.r.title')}</span></span>}
      description={view.kind === 'questions' ? subtitle : undefined} footer={footer}>
      <div data-testid="quiz-modal" data-view={view.kind} dir={lang === 'ar' ? 'rtl' : 'ltr'} lang={lang} className="flex flex-col gap-3">
        {view.kind === 'loading' && [0, 1, 2].map((i) => <Skeleton key={i} className="h-32 w-full" />)}
        {view.kind === 'error' && <ScreenState kind="error" traceId={view.error?.traceId} onRetry={() => setRound((n) => n + 1)} />}
        {view.kind === 'final' && <ScreenState kind="empty" title={t('trn.r.finalT')} description={t('trn.r.finalD')} />}
        {view.kind === 'passed' && <ScreenState kind="success" title={t('trn.r.alreadyT')} description={t('trn.r.alreadyD')} />}
        {view.kind === 'questions' && <QuizQuestions attempt={view.attempt} answers={answers} setAnswers={setAnswers} />}
        {view.kind === 'result' && <Result attempt={view.attempt} result={view.result} answers={answers} />}
      </div>
    </Modal>
  );
}

/** The question list of the knowledge check (exported for the design kit). */
export function QuizQuestions({ attempt, answers, setAnswers }: { attempt: AttemptStart; answers: Record<string, string[]>; setAnswers: (f: (a: Record<string, string[]>) => Record<string, string[]>) => void }) {
  const { t } = useTranslation();
  const fallback = attempt.questions.some((q) => q.fallback);
  return (
    <>
      {fallback && <Callout icon={<Languages />}><span className="text-[12.5px]" data-testid="quiz-fallback">{t('trn.r.fallback')}</span></Callout>}
      {attempt.questions.map((q, qi) => {
        const multi = q.type === 'multi';
        const chosen = answers[q.id] ?? [];
        const legendId = `q-${q.id}`;
        return (
          <fieldset key={q.id} className="p-4 rounded-2xl border border-[var(--border)]" data-testid="quiz-q" aria-labelledby={legendId}>
            <legend id={legendId} className="contents">
              <span className="block font-semibold text-[14px] mb-3" dir={q.fallback ? 'ltr' : undefined}>
                <span className="c-brand">{`${qi + 1}. `}</span>{q.text}
                {multi && <span className="block text-[12px] muted font-normal mt-1">{t('trn.r.multiHint')}</span>}
              </span>
            </legend>
            <div className="flex flex-col gap-2" role={multi ? 'group' : 'radiogroup'} aria-labelledby={legendId}>
              {q.options.map((o) => {
                const on = chosen.includes(o.id);
                return (
                  <label key={o.id} className={cn('flex items-center gap-3 p-2.5 rounded-xl border cursor-pointer', on ? 'border-[var(--brand)] bg-[var(--brand-soft)]' : 'border-[var(--border)]')}
                    data-testid="quiz-option" data-selected={on}>
                    <input type={multi ? 'checkbox' : 'radio'} className="check" name={q.id} checked={on}
                      onChange={(e) => setAnswers((a) => ({
                        ...a,
                        [q.id]: multi ? (e.target.checked ? [...(a[q.id] ?? []), o.id] : (a[q.id] ?? []).filter((x) => x !== o.id)) : [o.id],
                      }))} />
                    <span className="text-[13.5px]" dir={q.fallback ? 'ltr' : undefined}>{o.text}</span>
                  </label>
                );
              })}
            </div>
          </fieldset>
        );
      })}
      <p className="text-[12.5px] muted">{t('trn.r.bound')}</p>
    </>
  );
}

function Result({ attempt, result, answers }: { attempt: AttemptStart; result: AttemptResult; answers: Record<string, string[]> }) {
  const { t } = useTranslation();
  const review = useMemo(() => new Map((result.review ?? []).map((r) => [r.questionId, r])), [result.review]);
  return (
    <div data-testid="quiz-result" data-passed={result.passed} data-final={result.final}>
      {result.passed
        ? <ScreenState kind="success" title={t('trn.r.passedT', { score: result.score })} description={result.preview ? t('trn.r.previewD') : t('trn.r.passedD')} />
        : result.final
          ? <ScreenState kind="empty" title={t('trn.r.finalT')} description={t('trn.r.scoreD', { score: result.score, mark: result.passMark })} />
          : <ScreenState kind="empty" title={t('trn.r.failedT', { score: result.score, mark: result.passMark })}
            description={result.preview ? t('trn.r.previewD') : t('trn.r.left', { count: result.attemptsLeft ?? 0 })} />}
      {result.review && (
        <ol className="flex flex-col gap-2 mt-2" data-testid="quiz-review-list">
          {attempt.questions.map((q, i) => {
            const r = review.get(q.id);
            const right = r?.correct ?? false;
            const correct = q.options.filter((o) => r?.correctOptionIds.includes(o.id)).map((o) => o.text);
            return (
              <li key={q.id} className="flex items-start gap-2 text-[13px] p-2.5 rounded-xl bg-[var(--surface-2)]">
                {right ? <CircleCheck className="ic c-success shrink-0 mt-0.5" aria-hidden /> : <CircleX className="ic c-danger shrink-0 mt-0.5" aria-hidden />}
                <span className="sr-only">{right ? t('trn.r.right') : t('trn.r.wrong')}</span>
                <span><span className="font-semibold">{`${i + 1}. ${q.text}`}</span>
                  {!right && <span className="block muted">{t('trn.r.correctWas', { answer: correct.join(' · ') })}</span>}
                  {right && (answers[q.id]?.length ?? 0) > 0 && null}
                </span>
              </li>
            );
          })}
        </ol>
      )}
    </div>
  );
}
