import { useEffect, useState } from 'react';
import { Link } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { ChevronDown, ExternalLink, GraduationCap, ListChecks, MessageCircleQuestion, Plus, Sparkles, Trash2 } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { ApiError, api } from '@epms/api-client';
import { AiLabel, Button, Chip, Field, IconButton, Input, ScreenState, Skeleton, Switch, Textarea, toast } from '@epms/ui';
import { useApiErrorToast } from '../iam/lib';
import { useFmt } from '../adm/components';
import { useReadingLanguage } from '../lib/reading';
import type { DocumentDetail } from '../lib/types';
import type { EditorPanelProps } from '../authoring/slots';
import { TRN_KEY, useDocumentLearning, useLearningEditor } from './lib';
import type { LearningEditor, LearningView } from './types';

/** "Summary & FAQ" tab of the document page (M11 §7.3): content language follows the reader's toggle. */
export function SummaryTab({ detail }: { detail: DocumentDetail }) {
  const { t, i18n } = useTranslation();
  const doc = detail.document;
  const lang = useReadingLanguage(doc.code, i18n.language === 'ar' ? 'ar' : 'en');
  const q = useDocumentLearning(doc.id, lang, doc.status !== "draft");
  if (q.isPending) return <div className="card-b flex flex-col gap-3" data-testid="learning-loading"><Skeleton className="h-16 w-full" /><Skeleton className="h-28 w-full" /></div>;
  if (q.error) return <div className="card-b"><ScreenState kind="error" traceId={q.error.traceId} onRetry={() => void q.refetch()} /></div>;
  const l = q.data;
  if (!l || (!l.summary && !l.highlights && l.faqs.length === 0 && l.training.length === 0)) {
    return <div className="card-b"><ScreenState kind="empty" title={t('trn.l.emptyT')} description={t('trn.l.emptyD')} /></div>;
  }
  return <LearningContent l={l} lang={lang} />;
}

/** The Summary & FAQ content: summary, key points, FAQ and training links in the reading language (exported for the design kit). */
export function LearningContent({ l, lang }: { l: LearningView; lang: 'en' | 'ar' }) {
  const { t } = useTranslation();
  const fmt = useFmt();
  const dir = lang === 'ar' ? 'rtl' : 'ltr';
  return (
    <div className="card-b lg:!p-8 flex flex-col gap-5" data-testid="learning-tab" data-lang={lang}>
      {l.fallback && <p className="text-[12px] muted" data-testid="learning-fallback">{t('trn.r.fallback')}</p>}
      {l.summary && (
        <section aria-labelledby="l-summary">
          <h3 id="l-summary" className="font-semibold mb-1">{t('trn.l.summary')}</h3>
          <p className="text-2 leading-relaxed" data-testid="learning-summary" dir={dir} lang={lang}>{l.summary.text}</p>
        </section>
      )}
      {l.highlights && l.highlights.items.length > 0 && (
        <section className="p-4 rounded-2xl ai-glow" aria-labelledby="l-hl" data-testid="learning-highlights">
          <div className="flex items-center gap-2 mb-2 flex-wrap">
            <span id="l-hl" className="ai-label"><Sparkles className="ic" aria-hidden />{t('trn.l.highlights')}</span>
            {l.highlights.ai && <span className="text-[11px] muted" data-testid="learning-ai-caption">{t('trn.l.aiApproved')}</span>}
          </div>
          <ul className="list-disc ps-5 flex flex-col gap-1.5 text-[13.5px]" dir={dir} lang={lang}>{l.highlights.items.map((h, i) => <li key={i}>{h}</li>)}</ul>
        </section>
      )}
      {l.faqs.length > 0 && (
        <section aria-labelledby="l-faq">
          <h3 id="l-faq" className="font-semibold mb-2">{t('trn.l.faq')}</h3>
          {l.faqs.map((f) => (
            <details key={f.id} className="border border-[var(--border)] rounded-xl mb-2 group" data-testid="learning-faq">
              <summary className="px-4 py-3 cursor-pointer font-semibold text-[13.5px] flex items-center justify-between gap-3">
                <span dir={dir} lang={lang}>{f.question}</span>
                <span className="flex items-center gap-2">
                  {f.promoted && <Chip tone="sky" dot={false}>{t('trn.l.promoted')}</Chip>}
                  <ChevronDown className="ic muted transition-transform group-open:rotate-180" aria-hidden />
                </span>
              </summary>
              <div className="px-4 pb-3 text-[13px] text-2" dir={dir} lang={lang}>{f.answer}</div>
            </details>
          ))}
        </section>
      )}
      {l.training.length > 0 && (
        <section aria-labelledby="l-train">
          <h3 id="l-train" className="font-semibold mb-2">{t('trn.l.training')}</h3>
          <div className="flex flex-col gap-2">
            {l.training.map((c) => (
              <a key={c.id} href={c.url} target="_blank" rel="noopener noreferrer" className="flex items-center gap-3 p-3 rounded-xl border border-[var(--border)] hover:bg-[var(--surface-2)]" data-testid="learning-course">
                <span className="tile t-sky" aria-hidden><GraduationCap className="ic" /></span>
                <span className="flex-1 min-w-0">
                  <span className="block font-semibold text-[13.5px]" dir={dir} lang={lang}>{c.title}</span>
                  <span className="block text-[12px] muted">{t('trn.l.opensLms')}</span>
                </span>
                {c.completedAt
                  ? <Chip tone="green" data-testid="learning-course-done">{t('trn.l.completed', { date: fmt.day(c.completedAt, { day: 'numeric', month: 'short' }) })}</Chip>
                  : c.requiredBeforeAck && <Chip tone="amber">{t('trn.l.required')}</Chip>}
                <ExternalLink className="ic muted" aria-hidden /><span className="sr-only">{t('trn.l.newTab')}</span>
              </a>
            ))}
          </div>
        </section>
      )}
    </div>
  );
}

/** Header action on the document page: opens the quiz builder for editors. */
export function QuizAction({ detail }: { detail: DocumentDetail }) {
  const { t } = useTranslation();
  const d = detail.document;
  if (!d.canEdit) return null;
  return <Link to="/documents/$code/quiz" params={{ code: d.code }} className="btn btn-secondary btn-sm" data-testid="open-quiz"><ListChecks className="ic" aria-hidden />{t('trn.act.quiz')}</Link>;
}

interface FaqRow { id: string | null; qEn: string; qAr: string; aEn: string; aAr: string }
interface Form { sumEn: string; sumAr: string; hlEn: string[]; hlAr: string[]; faqs: FaqRow[] }

const toForm = (e: LearningEditor): Form => ({
  sumEn: e.summary?.en ?? '', sumAr: e.summary?.ar ?? '',
  hlEn: e.highlights?.en ?? [], hlAr: e.highlights?.ar ?? [],
  faqs: e.faqs.map((f) => ({ id: f.id, qEn: f.qEn, qAr: f.qAr ?? '', aEn: f.aEn, aAr: f.aAr ?? '' })),
});

/** "Learning" side tab of the editor (M11 §7.4): summary, highlights and FAQ in EN/AR, AI drafts to accept or discard, LMS links. */
export function LearningPanel({ view }: EditorPanelProps) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const q = useLearningEditor(view.version.id);
  const [form, setForm] = useState<Form | null>(null);
  const [errors, setErrors] = useState<Record<string, string[]>>({});
  const [busy, setBusy] = useState(false);
  useEffect(() => { if (q.data) setForm(toForm(q.data)); }, [q.data]);

  if (q.error) return <div className="card-b"><ScreenState kind={q.error.status === 403 ? 'forbidden' : 'error'} traceId={q.error.traceId} onRetry={() => void q.refetch()} /></div>;
  if (q.isPending || !form) return <div className="card-b flex flex-col gap-3"><Skeleton className="h-24 w-full" /><Skeleton className="h-24 w-full" /></div>;
  const e = q.data!;
  // The endpoint answers 403 to non-editors, and learning aids stay editable after the version leaves draft (FAQ answers are added later too),
  // so the panel does not follow the editor's content lock.
  const ro = false;
  const set = (patch: Partial<Form>) => setForm((f) => ({ ...f!, ...patch }));
  const err = (k: string) => (errors[k] ?? []).map((c) => t(`trn.err.${c.split(':')[0]}`, { lang: t('lang.ar') })).join(' ') || undefined;

  const save = async () => {
    setBusy(true);
    try {
      const r = await api.put<LearningEditor>(`/trn/versions/${e.versionId}/learning`, {
        summary: { en: form.sumEn, ar: form.sumAr },
        highlights: { en: form.hlEn, ar: form.hlAr },
        faqs: form.faqs.map((f) => ({ id: f.id, qEn: f.qEn, qAr: f.qAr, aEn: f.aEn, aAr: f.aAr })),
      });
      qc.setQueryData([...TRN_KEY, 'learning-edit', e.versionId], r.data);
      setErrors({});
      toast.success(t('trn.l.saved'));
      void qc.invalidateQueries({ queryKey: [...TRN_KEY, 'learning'] });
    } catch (x) {
      if (x instanceof ApiError && x.code === 'learning_invalid') { setErrors(x.fieldErrors); toast.error(t('trn.b.invalid')); } else onError(x);
    } finally { setBusy(false); }
  };
  const review = async (id: string, action: 'accept' | 'discard') => {
    setBusy(true);
    try {
      const r = await api.post<LearningEditor>(`/trn/learning/${id}/${action}`);
      qc.setQueryData([...TRN_KEY, 'learning-edit', e.versionId], r);
      toast.success(action === 'accept' ? t('trn.b.accepted') : t('trn.b.discarded'));
    } catch (x) { onError(x); } finally { setBusy(false); }
  };

  const list = (key: 'hlEn' | 'hlAr', dir: 'ltr' | 'rtl', label: string) => (
    <div className="flex flex-col gap-1.5" dir={dir}>
      <span className="text-[12px] muted">{label}</span>
      {form[key].map((h, i) => (
        <div key={i} className="flex items-center gap-1.5">
          <Input inputSize="sm" aria-label={`${label} ${i + 1}`} value={h} maxLength={e.limits.highlight} disabled={ro}
            onChange={(ev) => set({ [key]: form[key].map((x, j) => (j === i ? ev.target.value : x)) } as Partial<Form>)} data-testid={`learning-${key}`} />
          {!ro && <IconButton label={t('trn.l.removeN', { n: i + 1 })} onClick={() => set({ [key]: form[key].filter((_, j) => j !== i) } as Partial<Form>)}><Trash2 /></IconButton>}
        </div>
      ))}
      {!ro && form[key].length < e.limits.highlights && <Button variant="ghost" size="sm" icon={<Plus />} onClick={() => set({ [key]: [...form[key], ''] } as Partial<Form>)} data-testid={`learning-add-${key}`}>{t('trn.l.addHighlight')}</Button>}
    </div>
  );

  return (
    <div className="card-b flex flex-col gap-5 text-[13px]" data-testid="learning-panel">
      {[e.summaryDraft, e.highlightsDraft].filter(Boolean).map((d) => (
        <div key={d!.id} className="p-3 rounded-xl ai-glow" data-testid="learning-draft">
          <AiLabel>{t('trn.b.aiDraft')}</AiLabel>
          <p className="mt-2 text-[12.5px] whitespace-pre-line">{'en' in d! && Array.isArray(d!.en) ? (d!.en as string[]).join('\n') : (d!.en as string)}</p>
          {!ro && <div className="flex gap-2 mt-2">
            <Button variant="success" size="sm" loading={busy} onClick={() => void review(d!.id, 'accept')} data-testid="learning-accept">{t('trn.b.accept')}</Button>
            <Button variant="ghost" size="sm" disabled={busy} onClick={() => void review(d!.id, 'discard')}>{t('trn.b.discard')}</Button>
          </div>}
        </div>
      ))}
      <section className="flex flex-col gap-2" aria-labelledby="lp-sum">
        <h3 id="lp-sum" className="font-semibold">{t('trn.l.summary')}</h3>
        <Field label={t('trn.l.en')} error={err('summary')}>{(id, desc) => <Textarea id={id} aria-describedby={desc} rows={4} maxLength={e.limits.summary} value={form.sumEn} disabled={ro} onChange={(ev) => set({ sumEn: ev.target.value })} data-testid="learning-sum-en" />}</Field>
        <Field label={t('trn.l.ar')} required={e.requiresArabic}>{(id, desc) => <Textarea id={id} aria-describedby={desc} rows={4} dir="rtl" lang="ar" maxLength={e.limits.summary} value={form.sumAr} disabled={ro} onChange={(ev) => set({ sumAr: ev.target.value })} data-testid="learning-sum-ar" />}</Field>
      </section>
      <section className="flex flex-col gap-2" aria-labelledby="lp-hl">
        <h3 id="lp-hl" className="font-semibold">{t('trn.l.highlights')}</h3>
        {err('highlights') && <p className="c-danger text-[12px]" role="alert">{err('highlights')}</p>}
        {list('hlEn', 'ltr', t('trn.l.en'))}
        {list('hlAr', 'rtl', t('trn.l.ar'))}
      </section>
      <section className="flex flex-col gap-2" aria-labelledby="lp-faq">
        <h3 id="lp-faq" className="font-semibold flex items-center gap-2"><MessageCircleQuestion className="ic muted" aria-hidden />{t('trn.l.faq')}</h3>
        {form.faqs.map((f, i) => (
          <div key={f.id ?? `n-${i}`} className="p-3 rounded-xl border border-[var(--border)] flex flex-col gap-1.5" data-testid="learning-faq-row">
            <div className="flex items-center gap-2"><span className="font-semibold text-[12px] flex-1">{t('trn.l.faqN', { n: i + 1 })}</span>
              {!ro && <IconButton label={t('trn.l.removeN', { n: i + 1 })} onClick={() => set({ faqs: form.faqs.filter((_, j) => j !== i) })}><Trash2 /></IconButton>}</div>
            {err(`faqs[${i}]`) && <p className="c-danger text-[12px]" role="alert">{err(`faqs[${i}]`)}</p>}
            {(['qEn', 'aEn', 'qAr', 'aAr'] as const).map((k) => (
              <Input key={k} inputSize="sm" aria-label={t(`trn.l.${k}`, { n: i + 1 })} placeholder={t(`trn.l.${k}`, { n: i + 1 })} dir={k.endsWith('Ar') ? 'rtl' : 'ltr'} lang={k.endsWith('Ar') ? 'ar' : 'en'}
                value={f[k]} disabled={ro} onChange={(ev) => set({ faqs: form.faqs.map((x, j) => (j === i ? { ...x, [k]: ev.target.value } : x)) })} data-testid={`learning-faq-${k}`} />
            ))}
          </div>
        ))}
        {!ro && form.faqs.length < e.limits.faqs && <Button variant="ghost" size="sm" icon={<Plus />} onClick={() => set({ faqs: [...form.faqs, { id: null, qEn: '', qAr: '', aEn: '', aAr: '' }] })} data-testid="learning-add-faq">{t('trn.l.addFaq')}</Button>}
      </section>
      {!ro && <Button variant="primary" loading={busy} onClick={() => void save()} data-testid="learning-save">{t('common.save')}</Button>}
      <LmsLinks documentId={view.document.id} links={e.links} versionId={e.versionId} readOnly={ro} requiresArabic={e.requiresArabic} />
    </div>
  );
}

function LmsLinks({ documentId, versionId, links, readOnly, requiresArabic }: { documentId: string; versionId: string; links: LearningEditor['links']; readOnly: boolean; requiresArabic: boolean }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [draft, setDraft] = useState({ titleEn: '', titleAr: '', url: '', requiredBeforeAck: false });
  const [errors, setErrors] = useState<Record<string, string[]>>({});
  const [busy, setBusy] = useState(false);
  const reload = () => qc.invalidateQueries({ queryKey: [...TRN_KEY, 'learning-edit', versionId] });
  const add = async () => {
    setBusy(true);
    try {
      await api.post(`/trn/documents/${documentId}/lms-links`, { ...draft, kind: 'url' });
      setDraft({ titleEn: '', titleAr: '', url: '', requiredBeforeAck: false });
      setErrors({});
      toast.success(t('trn.lms.added'));
      await reload();
    } catch (x) {
      if (x instanceof ApiError && x.code === 'lms_link_invalid') setErrors(x.fieldErrors); else onError(x);
    } finally { setBusy(false); }
  };
  const remove = async (id: string) => {
    try { await api.delete(`/trn/documents/${documentId}/lms-links/${id}`); toast.success(t('trn.lms.removed')); await reload(); } catch (x) { onError(x); }
  };
  const msg = (k: string) => (errors[k] ?? []).map((c) => t(`trn.err.${c.split(':')[0]}`, { lang: t('lang.ar') })).join(' ') || undefined;
  return (
    <section className="flex flex-col gap-2" aria-labelledby="lp-lms" data-testid="learning-lms">
      <h3 id="lp-lms" className="font-semibold flex items-center gap-2"><GraduationCap className="ic muted" aria-hidden />{t('trn.lms.title')}</h3>
      {links.length === 0 && <p className="muted text-[12.5px]">{t('trn.lms.none')}</p>}
      {links.map((l) => (
        <div key={l.id} className="flex items-center gap-2 p-2 rounded-lg bg-[var(--surface-2)]" data-testid="learning-lms-row">
          <span className="flex-1 min-w-0"><span className="block font-semibold truncate">{l.titleEn}</span><span className="block text-[11.5px] muted truncate" dir="ltr">{l.url}</span></span>
          {l.requiredBeforeAck && <Chip tone="amber" dot={false}>{t('trn.l.required')}</Chip>}
          {!readOnly && <IconButton label={t('trn.lms.remove', { title: l.titleEn })} onClick={() => void remove(l.id)}><Trash2 /></IconButton>}
        </div>
      ))}
      {!readOnly && (
        <div className="flex flex-col gap-1.5 p-3 rounded-xl border border-dashed border-[var(--border)]">
          <Field label={t('trn.lms.titleEn')} error={msg('titleEn')}>{(id, d) => <Input id={id} aria-describedby={d} inputSize="sm" value={draft.titleEn} onChange={(e) => setDraft({ ...draft, titleEn: e.target.value })} data-testid="lms-title" />}</Field>
          <Field label={t('trn.lms.titleAr')} required={requiresArabic} error={msg('titleAr')}>{(id, d) => <Input id={id} aria-describedby={d} inputSize="sm" dir="rtl" lang="ar" value={draft.titleAr} onChange={(e) => setDraft({ ...draft, titleAr: e.target.value })} data-testid="lms-title-ar" />}</Field>
          <Field label={t('trn.lms.url')} error={msg('url')}>{(id, d) => <Input id={id} aria-describedby={d} inputSize="sm" dir="ltr" type="url" placeholder="https://" value={draft.url} onChange={(e) => setDraft({ ...draft, url: e.target.value })} data-testid="lms-url" />}</Field>
          <Switch label={t('trn.lms.requiredBefore')} checked={draft.requiredBeforeAck} onChange={(e) => setDraft({ ...draft, requiredBeforeAck: e.target.checked })} />
          <p className="text-[11.5px] muted">{t('trn.lms.ltiLater')}</p>
          <Button variant="secondary" size="sm" icon={<Plus />} loading={busy} disabled={!draft.titleEn.trim() || !draft.url.trim()} onClick={() => void add()} data-testid="lms-add">{t('trn.lms.add')}</Button>
        </div>
      )}
    </section>
  );
}
