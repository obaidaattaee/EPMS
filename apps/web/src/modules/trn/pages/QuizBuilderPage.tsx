import { useEffect, useMemo, useState } from 'react';
import { Link, useNavigate, useParams, useSearch } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { ArrowDown, ArrowUp, BarChart3, Copy, Eye, Lock, Plus, Settings2, Sparkles, Trash2 } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { AiLabel, Button, Callout, Card, Chip, IconButton, Input, Modal, ScreenState, Select, Skeleton, Switch, Textarea, Tooltip, cn, toast } from '@epms/ui';
import { Page } from '../../../pages/system';
import { useSession } from '../../../lib/session';
import { useApiErrorToast } from '../../iam/lib';
import type { DocumentDetail } from '../../lib/types';
import { TRN_KEY, blankQuestion, markCorrect, moveItem, quizErrors, retype, toSaveRequest, useQuizBuilder } from '../lib';
import type { BuilderQuestion, QuizBuilder, QuizSettings } from '../types';
import { QuizModal } from '../runner';
import { QuizStatsDrawer } from '../stats';

/** A question text field that grows with its text and wraps on a phone (G-M11-3). */
const QUESTION_FIELD = 'font-semibold resize-none [field-sizing:content] min-h-[40px] max-h-[240px] whitespace-pre-wrap break-words';

const ATTEMPT_CHOICES = ['1', '2', '3', '5', 'unlimited'] as const;

/** Quiz builder (M11 §7.1): `/documents/:code/quiz`, the working version unless `?version=`. */
export function QuizBuilderPage() {
  const { i18n } = useTranslation();
  const { code } = useParams({ from: '/documents/$code/quiz' });
  const search = useSearch({ from: '/documents/$code/quiz' });
  const lang = i18n.language === 'ar' ? 'ar' : 'en';
  const doc = useApiQuery<DocumentDetail>(['lib', 'doc', code], `/lib/documents/${encodeURIComponent(code)}`, { retry: (n, e) => e.status !== 404 && n < 2 });
  const q = useQuizBuilder(doc.data?.document.id, search.version ?? null, lang);
  const error = doc.error ?? q.error;
  if (error) {
    return (
      <Page><Card className="mt-6 max-w-xl mx-auto">
        {error.status === 403 ? <ScreenState kind="forbidden" /> : error.status === 404 ? <ScreenState kind="notFound" />
          : <ScreenState kind="error" traceId={error.traceId} onRetry={() => { void doc.refetch(); void q.refetch(); }} />}
      </Card></Page>
    );
  }
  if (!q.data) {
    return (
      <Page><div className="max-w-[1200px] mx-auto" data-testid="quiz-loading">
        <Skeleton className="h-8 w-64" /><div className="grid lg:grid-cols-[1fr_320px] gap-4 mt-6"><div className="flex flex-col gap-3"><Skeleton className="h-48" /><Skeleton className="h-48" /></div><Skeleton className="h-80" /></div>
      </div></Page>
    );
  }
  return <Builder key={`${q.data.version.id}:${q.data.quiz?.version ?? 0}`} b={q.data} code={code} />;
}

const DEFAULTS: QuizSettings = { passMark: 80, attemptsAllowed: 2, randomize: true, drawFromBank: false, drawCount: null };

function Builder({ b, code }: { b: QuizBuilder; code: string }) {
  const { t, i18n } = useTranslation();
  const qc = useQueryClient();
  const navigate = useNavigate();
  const onError = useApiErrorToast();
  const { flags } = useSession();
  const editable = b.editable;
  const [questions, setQuestions] = useState<BuilderQuestion[]>(b.questions);
  const [settings, setSettings] = useState<QuizSettings>(b.quiz ?? DEFAULTS);
  const [dirty, setDirty] = useState(false);
  const [busy, setBusy] = useState(false);
  const [errors, setErrors] = useState<{ settings: string[]; byIndex: Record<number, string[]> }>({ settings: [], byIndex: {} });
  const [arabic, setArabic] = useState<Record<number, boolean>>({});
  const [confirmDelete, setConfirmDelete] = useState<number | null>(null);
  const [preview, setPreview] = useState(false);
  const [stats, setStats] = useState(false);

  // Server-side errors of the saved quiz (keyed by question id) until the author edits it.
  useEffect(() => {
    const byIndex: Record<number, string[]> = {};
    b.questions.forEach((q, i) => { const e = q.id ? b.errors.questions[q.id] : undefined; if (e?.length) byIndex[i] = e; });
    setErrors({ settings: b.errors.settings, byIndex });
  }, [b]);

  useEffect(() => {
    if (!dirty) return;
    const warn = (e: BeforeUnloadEvent) => { e.preventDefault(); };
    window.addEventListener('beforeunload', warn);
    return () => window.removeEventListener('beforeunload', warn);
  }, [dirty]);

  const tf = { trueEn: t('trn.b.true', { lng: 'en' }), falseEn: t('trn.b.false', { lng: 'en' }), trueAr: t('trn.b.true', { lng: 'ar' }), falseAr: t('trn.b.false', { lng: 'ar' }) };
  const update = (i: number, f: (q: BuilderQuestion) => BuilderQuestion) => { setQuestions((qs) => qs.map((q, j) => (j === i ? f(q) : q))); setDirty(true); };
  // Reorder (G-M11-2): the saved order is the list order; per-question UI state moves with the question.
  const move = (from: number, to: number) => {
    setQuestions((qs) => moveItem(qs, from, to));
    setArabic((a) => ({ ...a, [from]: !!a[to], [to]: !!a[from] }));
    setErrors((e) => ({ settings: e.settings, byIndex: { ...e.byIndex, [from]: e.byIndex[to] ?? [], [to]: e.byIndex[from] ?? [] } }));
    setDirty(true);
  };
  const setSetting = <K extends keyof QuizSettings>(k: K, v: QuizSettings[K]) => { setSettings((s) => ({ ...s, [k]: v })); setDirty(true); };
  const invalidate = () => qc.invalidateQueries({ queryKey: [...TRN_KEY, 'builder', b.document.id] });

  const save = async (): Promise<boolean> => {
    setBusy(true);
    try {
      const r = await api.put<QuizBuilder>(`/trn/versions/${b.version.id}/quiz?lang=${i18n.language}`, toSaveRequest(settings, questions, b.quiz?.version));
      toast.success(r.data.ready ? t('trn.b.savedReady') : t('trn.b.saved'));
      setDirty(false);
      await invalidate();
      return true;
    } catch (e) {
      const fe = quizErrors(e);
      if (fe) {
        setErrors(fe);
        // Open the Arabic fields of the questions that miss them.
        setArabic((a) => ({ ...a, ...Object.fromEntries(Object.entries(fe.byIndex).filter(([, c]) => c.some((x) => x.startsWith('missing_translation'))).map(([i]) => [Number(i), true])) }));
        toast.error(t('trn.b.invalid'));
      } else onError(e);
      return false;
    } finally { setBusy(false); }
  };

  const review = async (id: string, action: 'accept' | 'discard') => {
    if (dirty && !(await save())) return;
    setBusy(true);
    try {
      await api.post<QuizBuilder>(`/trn/versions/${b.version.id}/quiz/questions/${id}/${action}?lang=${i18n.language}`);
      toast.success(action === 'accept' ? t('trn.b.accepted') : t('trn.b.discarded'));
      await invalidate();
    } catch (e) {
      const fe = quizErrors(e);
      if (fe) { setErrors(fe); toast.error(t('trn.b.invalid')); } else onError(e);
    } finally { setBusy(false); }
  };

  const copyForward = async (from: string) => {
    setBusy(true);
    try {
      await api.post(`/trn/versions/${b.version.id}/quiz/copy-from/${from}?lang=${i18n.language}`);
      toast.success(t('trn.b.copied'));
      await invalidate();
    } catch (e) { onError(e); } finally { setBusy(false); }
  };

  const clauseOptions = useMemo(() => [
    { value: '', label: t('trn.b.noClause') },
    ...b.clauses.map((c) => ({ value: c.key, label: `§${c.number} — ${c.text.length > 60 ? `${c.text.slice(0, 60)}…` : c.text}` })),
  ], [b.clauses, t]);
  const clauseNumber = (key: string | null) => b.clauses.find((c) => c.key === key)?.number;
  const bank = questions.filter((q) => !q.pending && q.inBank).length;
  const pendingAi = questions.some((q) => q.pending);

  return (
    <Page><div className="max-w-[1200px] mx-auto" data-testid="quiz-builder" data-editable={editable}>
      <div className="page-h">
        <div>
          <h1 className="page-title">{t('nav.quiz')}</h1>
          <div className="page-sub"><Link to="/documents/$code" params={{ code }} className="link"><span dir="ltr">{`${b.document.code} · ${b.version.label}`}</span></Link> · {b.document.title}</div>
        </div>
        <div className="flex items-center gap-2 flex-wrap">
          <Chip tone={b.ready ? 'green' : 'amber'} data-testid="quiz-status">{b.ready ? t('trn.b.ready') : t('trn.b.notReady')}</Chip>
          {b.canStats && b.quiz && <Button variant="secondary" size="sm" icon={<BarChart3 />} onClick={() => setStats(true)} data-testid="quiz-stats-open">{t('trn.s.open')}</Button>}
          {b.questions.some((q) => !q.pending) && <Button variant="secondary" size="sm" icon={<Eye />} disabled={dirty} onClick={() => setPreview(true)} data-testid="quiz-preview">{t('trn.b.preview')}</Button>}
          {/* G-M11-4: with the AI flag off the button is hidden, not shown disabled (M22 brings question generation). */}
          {editable && flags['ai.assistant'] && (
            <Tooltip content={t('trn.b.aiOff')}><span tabIndex={0}><Button className="ai-glow c-violet" size="sm" icon={<Sparkles />} disabled data-testid="quiz-ai">{t('trn.b.aiGen')}</Button></span></Tooltip>
          )}
        </div>
      </div>

      {!editable && (
        <Callout icon={<Lock />}><div className="flex items-center gap-3 flex-wrap" data-testid="quiz-locked">
          <span className="text-[13px] flex-1">{t('trn.b.locked')}</span>
          {b.newerDraft && (
            <Button size="sm" variant="secondary" icon={<Copy />} onClick={() => void navigate({ to: '/documents/$code/quiz', params: { code }, search: { version: b.newerDraft!.versionId } })} data-testid="quiz-open-draft">
              {t('trn.b.openDraft', { label: b.newerDraft.label })}
            </Button>
          )}
        </div></Callout>
      )}
      {editable && b.copyFrom && questions.length === 0 && (
        <Callout icon={<Copy />}><div className="flex items-center gap-3 flex-wrap" data-testid="quiz-copy">
          <span className="text-[13px] flex-1">{t('trn.b.copyOffer', { label: b.copyFrom.label ?? '', count: b.copyFrom.questions })}</span>
          <Button size="sm" variant="primary" loading={busy} onClick={() => void copyForward(b.copyFrom!.versionId)} data-testid="quiz-copy-btn">{t('trn.b.copy')}</Button>
        </div></Callout>
      )}
      {editable && pendingAi && <Callout icon={<Sparkles className="c-violet" />}><span className="text-[13px]" data-testid="quiz-pending-ai">{t('trn.b.pendingAi')}</span></Callout>}

      <div className="grid grid-cols-1 lg:grid-cols-[1fr_320px] gap-4 mt-4">
        <div className="flex flex-col gap-3">
          {questions.length === 0 && <Card><ScreenState kind="empty" title={t('trn.b.emptyT')} description={editable ? t('trn.b.emptyD') : t('trn.b.emptyRo')} /></Card>}
          {questions.map((q, qi) => {
            const errs = errors.byIndex[qi] ?? [];
            const arOpen = !!arabic[qi];
            const missingAr = b.requiresArabic && (!q.textAr?.trim() || (q.type !== 'tf' && q.options.some((o) => !o.textAr?.trim())));
            const number = clauseNumber(q.clauseKey);
            return (
              <section key={q.id ?? `new-${qi}`} className={cn('card p-4 fade-in', q.pending && 'ai-glow')} data-testid="quiz-card" data-pending={q.pending} aria-label={t('trn.b.qN', { n: qi + 1 })}>
                <div className="flex items-center gap-2 mb-3 flex-wrap">
                  <span className="tile sm t-navy" aria-hidden><b>{qi + 1}</b></span>
                  <Select className="input-sm !w-auto" aria-label={t('trn.b.type')} value={q.type} disabled={!editable}
                    options={(['single', 'multi', 'tf'] as const).map((v) => ({ value: v, label: t(`trn.type.${v}`) }))}
                    onChange={(e) => update(qi, (x) => retype(x, e.target.value as BuilderQuestion['type'], tf))} data-testid="quiz-type" />
                  {q.pending && <AiLabel>{t('trn.b.aiDraft')}</AiLabel>}
                  {!q.pending && q.source === 'ai' && <span className="text-[11.5px] muted">{t('trn.b.aiAccepted')}</span>}
                  <div className="flex-1" />
                  <span className="tag" dir="ltr" data-testid="quiz-clause-tag">{number ? `§${number}` : '§—'}</span>
                  <button type="button" className={cn('icon-btn relative', arOpen && 'on')} aria-pressed={arOpen} aria-label={t('trn.b.arToggle')} disabled={!editable && !q.textAr}
                    onClick={() => setArabic((a) => ({ ...a, [qi]: !arOpen }))} data-testid="quiz-ar-toggle" data-missing={missingAr}>
                    <span className="font-[Almarai] font-bold text-[14px]" aria-hidden>{t('trn.b.arGlyph')}</span>
                    {missingAr && <span className="absolute top-1 end-1 w-2 h-2 rounded-full bg-[var(--danger)]" aria-hidden />}
                  </button>
                  {editable && questions.length > 1 && <>
                    <IconButton label={t('trn.b.moveUp')} disabled={qi === 0} onClick={() => move(qi, qi - 1)} data-testid="quiz-move-up"><ArrowUp /></IconButton>
                    <IconButton label={t('trn.b.moveDown')} disabled={qi === questions.length - 1} onClick={() => move(qi, qi + 1)} data-testid="quiz-move-down"><ArrowDown /></IconButton>
                  </>}
                  {editable && <IconButton label={t('trn.b.delete')} className="danger" onClick={() => setConfirmDelete(qi)} data-testid="quiz-delete"><Trash2 /></IconButton>}
                </div>
                {/* G-M11-3: question texts grow with their content (a long question was cut off in a single-line field on a phone). */}
                <Textarea rows={1} className={QUESTION_FIELD} aria-label={t('trn.b.qText')} placeholder={t('trn.b.qPlaceholder')} value={q.textEn} disabled={!editable} dir="auto"
                  onChange={(e) => update(qi, (x) => ({ ...x, textEn: e.target.value }))} invalid={errs.includes('text_required')} data-testid="quiz-text" />
                {arOpen && (
                  <Textarea rows={1} className={`${QUESTION_FIELD} mt-2`} dir="rtl" lang="ar" aria-label={t('trn.b.qTextAr')} placeholder={t('trn.b.qPlaceholderAr')} value={q.textAr ?? ''} disabled={!editable}
                    onChange={(e) => update(qi, (x) => ({ ...x, textAr: e.target.value }))} invalid={errs.includes('missing_translation:ar') && !q.textAr?.trim()} data-testid="quiz-text-ar" />
                )}
                <div className="flex flex-col gap-2 mt-3" role={q.type === 'multi' ? 'group' : 'radiogroup'} aria-label={t('trn.b.correctOf', { n: qi + 1 })}>
                  {q.options.map((o, oi) => (
                    <div key={o.id ?? `o-${oi}`} className="flex items-center gap-3" data-testid="quiz-opt">
                      <input type={q.type === 'multi' ? 'checkbox' : 'radio'} className="check" name={`correct-${qi}`} checked={o.isCorrect} disabled={!editable}
                        aria-label={t('trn.b.markCorrect', { n: oi + 1 })} onChange={() => update(qi, (x) => markCorrect(x, oi))} data-testid="quiz-correct" />
                      <div className="flex-1 flex flex-col gap-1.5">
                        <Input inputSize="sm" aria-label={t('trn.b.optN', { n: oi + 1 })} value={o.textEn} disabled={!editable || q.type === 'tf'} dir="auto"
                          onChange={(e) => update(qi, (x) => ({ ...x, options: x.options.map((y, j) => (j === oi ? { ...y, textEn: e.target.value } : y)) }))} data-testid="quiz-opt-text" />
                        {arOpen && (
                          <Input inputSize="sm" dir="rtl" lang="ar" aria-label={t('trn.b.optNAr', { n: oi + 1 })} value={o.textAr ?? ''} disabled={!editable || q.type === 'tf'}
                            onChange={(e) => update(qi, (x) => ({ ...x, options: x.options.map((y, j) => (j === oi ? { ...y, textAr: e.target.value } : y)) }))} data-testid="quiz-opt-text-ar" />
                        )}
                      </div>
                      {o.isCorrect && <Chip tone="green" dot={false}>{t('trn.b.correct')}</Chip>}
                      {editable && q.type !== 'tf' && q.options.length > 2 && (
                        <IconButton label={t('trn.b.removeOpt', { n: oi + 1 })} onClick={() => update(qi, (x) => ({ ...x, options: x.options.filter((_, j) => j !== oi) }))}><Trash2 /></IconButton>
                      )}
                    </div>
                  ))}
                </div>
                <div className="flex items-center gap-3 mt-3 flex-wrap">
                  {editable && q.type !== 'tf' && q.options.length < 8 && (
                    <Button variant="ghost" size="sm" icon={<Plus />} onClick={() => update(qi, (x) => ({ ...x, options: [...x.options, { id: null, textEn: '', textAr: null, isCorrect: false }] }))} data-testid="quiz-add-opt">{t('trn.b.addOpt')}</Button>
                  )}
                  <div className="flex-1" />
                  <Select className="input-sm !w-auto max-w-[260px]" aria-label={t('trn.b.clause')} value={q.clauseKey ?? ''} disabled={!editable} options={clauseOptions}
                    onChange={(e) => update(qi, (x) => ({ ...x, clauseKey: e.target.value || null }))} data-testid="quiz-clause" />
                  {settings.drawFromBank && <Switch label={t('trn.b.inBank')} checked={q.inBank} disabled={!editable} onChange={(e) => update(qi, (x) => ({ ...x, inBank: e.target.checked }))} />}
                </div>
                {errs.length > 0 && (
                  <ul className="mt-3 text-[12.5px] c-danger list-disc ps-5" data-testid="quiz-errors" role="alert">
                    {errs.map((c) => <li key={c} data-code={c}>{t(`trn.err.${c.split(':')[0]}`, { lang: t('lang.ar') })}</li>)}
                  </ul>
                )}
                {q.pending && editable && q.id && (
                  <div className="flex gap-2 mt-3">
                    <Button variant="success" size="sm" loading={busy} onClick={() => void review(q.id!, 'accept')} data-testid="quiz-accept">{t('trn.b.accept')}</Button>
                    <Button variant="ghost" size="sm" disabled={busy} onClick={() => void review(q.id!, 'discard')} data-testid="quiz-discard">{t('trn.b.discard')}</Button>
                  </div>
                )}
              </section>
            );
          })}
          {editable && (
            <div className="flex gap-2 flex-wrap">
              {(['single', 'multi', 'tf'] as const).map((type) => (
                <Button key={type} variant="secondary" icon={<Plus />} data-testid={`quiz-add-${type}`}
                  onClick={() => { setQuestions((qs) => [...qs, blankQuestion(type, { ...tf, optionEn: (n) => t('trn.b.optDefault', { n, lng: 'en' }) })]); setDirty(true); }}>
                  {t(`trn.b.add.${type}`)}
                </Button>
              ))}
            </div>
          )}
        </div>

        <aside className="card h-fit lg:sticky lg:top-20" data-testid="quiz-settings" aria-labelledby="quiz-settings-title">
          <div className="card-h"><span className="tile t-violet" aria-hidden><Settings2 className="ic" /></span><h2 id="quiz-settings-title" className="card-title">{t('trn.b.settings')}</h2></div>
          <div className="card-b flex flex-col gap-4">
            <div className="field">
              <label className="label" htmlFor="quiz-pass">{t('trn.b.pass')}</label>
              <div className="flex items-center gap-3">
                <input id="quiz-pass" type="range" min={50} max={100} step={5} value={settings.passMark} disabled={!editable} className="flex-1 accent-[var(--brand)]"
                  aria-valuetext={t('trn.b.passValue', { mark: settings.passMark })} onChange={(e) => setSetting('passMark', Number(e.target.value))} data-testid="quiz-pass" />
                <b className="w-12 text-end num" dir="ltr">{`${settings.passMark}%`}</b>
              </div>
            </div>
            <div className="field">
              <label className="label" htmlFor="quiz-attempts">{t('trn.b.attempts')}</label>
              <Select id="quiz-attempts" value={settings.attemptsAllowed == null ? 'unlimited' : String(settings.attemptsAllowed)} disabled={!editable}
                options={ATTEMPT_CHOICES.map((v) => ({ value: v, label: v === 'unlimited' ? t('trn.b.unlimited') : v }))}
                onChange={(e) => setSetting('attemptsAllowed', e.target.value === 'unlimited' ? null : Number(e.target.value))} data-testid="quiz-attempts" />
            </div>
            <Switch label={t('trn.b.random')} checked={settings.randomize} disabled={!editable} onChange={(e) => setSetting('randomize', e.target.checked)} data-testid="quiz-random" />
            <Switch label={t('trn.b.bank')} checked={settings.drawFromBank} disabled={!editable} onChange={(e) => setSetting('drawFromBank', e.target.checked)} data-testid="quiz-bank" />
            {settings.drawFromBank && (
              <div className="field">
                <label className="label" htmlFor="quiz-draw">{t('trn.b.drawCount')}</label>
                <Input id="quiz-draw" type="number" min={1} max={bank} value={settings.drawCount ?? ''} disabled={!editable}
                  onChange={(e) => setSetting('drawCount', e.target.value ? Number(e.target.value) : null)} data-testid="quiz-draw" />
                <span className="text-[12px] muted">{t('trn.b.bankSize', { count: bank })}</span>
              </div>
            )}
            {errors.settings.length > 0 && (
              <ul className="text-[12.5px] c-danger list-disc ps-5" role="alert" data-testid="quiz-settings-errors">
                {errors.settings.map((c) => <li key={c} data-code={c}>{t(`trn.err.${c}`)}</li>)}
              </ul>
            )}
            <div className="p-3 rounded-xl bg-[var(--surface-2)] text-[12px] muted">{t('trn.b.br21')}</div>
          </div>
          {editable && (
            <div className="sticky-bar">
              <Button variant="ghost" disabled={!dirty || busy} onClick={() => { setQuestions(b.questions); setSettings(b.quiz ?? DEFAULTS); setDirty(false); setErrors({ settings: [], byIndex: {} }); }} data-testid="quiz-reset">{t('common.cancel')}</Button>
              <Button variant="primary" loading={busy} disabled={!dirty} onClick={() => void save()} data-testid="quiz-save">{t('common.save')}</Button>
            </div>
          )}
        </aside>
      </div>

      <Modal open={confirmDelete != null} onOpenChange={(o) => !o && setConfirmDelete(null)} title={t('trn.b.deleteT')} description={t('trn.b.deleteD')} closeLabel={t('hdr.close')}
        footer={<>
          <Button variant="ghost" onClick={() => setConfirmDelete(null)}>{t('common.cancel')}</Button>
          <Button variant="danger" onClick={() => { setQuestions((qs) => qs.filter((_, j) => j !== confirmDelete)); setArabic({}); setErrors({ settings: errors.settings, byIndex: {} }); setDirty(true); setConfirmDelete(null); }} data-testid="quiz-delete-confirm">{t('common.delete')}</Button>
        </>} />
      <QuizModal open={preview} onOpenChange={setPreview} versionId={b.version.id} lang={i18n.language === 'ar' ? 'ar' : 'en'} preview />
      {b.canStats && b.quiz && <QuizStatsDrawer open={stats} onOpenChange={setStats} versionId={b.version.id} />}
      {busy && <span className="sr-only" role="status">{t('state.loading')}</span>}
    </div></Page>
  );
}
