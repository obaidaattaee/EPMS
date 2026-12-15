import { useCallback, useEffect, useRef, useState, type ComponentType } from 'react';
import { Link } from '@tanstack/react-router';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { BadgeCheck, CircleCheck, CircleX, GraduationCap, ListChecks, Paperclip, Scroll, ShieldCheck, Timer } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { ApiError, api } from '@epms/api-client';
import { Button, Card, Checkbox, Chip, Field, Modal, ScreenState, Skeleton, Textarea, cn, toast } from '@epms/ui';
import { useApiErrorToast } from '../iam/lib';
import type { DocumentDetail } from '../lib/types';
import { onAttachmentOpened, useReadingLanguage } from '../lib/reading';
import { ATT_KEY, DueLabel, mmss } from './lib';
import { mergeProgress, type AttestationPanel, type ProgressResult } from './types';

/** Heartbeat period while the page is visible (ATT-03). The server caps each beat, so a faster client gains nothing. */
const BEAT_SECONDS = 15;

const panelKey = (documentId: string) => [...ATT_KEY, 'doc', documentId] as const;

/** The caller's open request for this document, or null (204 when there is none). */
export function useMyAttestation(documentId: string, enabled = true) {
  return useQuery<AttestationPanel | null, ApiError>({
    queryKey: panelKey(documentId),
    queryFn: async ({ signal }) => (await api.get<AttestationPanel | undefined>(`/att/documents/${documentId}/my`, signal)) ?? null,
    enabled,
  });
}

/** The knowledge check (M11 `<QuizModal>`): registered by the quiz module; renders its own modal and calls onPassed after a pass. */
export type QuizRunner = ComponentType<{ open: boolean; onOpenChange: (open: boolean) => void; versionId: string; lang: 'en' | 'ar'; onPassed: () => void; onReview: () => void }>;
let quizRunner: QuizRunner | null = null;
export function registerQuizRunner(c: QuizRunner) { quizRunner = c; }

/**
 * "Acknowledge this policy" (M10 §7.1) on the document page: read-proof rows driven by real scroll, visible-time heartbeats and attachment opens;
 * Take the quiz / I acknowledge; Decline. Shown when the reader has an open request and the document is Published.
 */
export function AcknowledgePanel({ detail }: { detail: DocumentDetail }) {
  const doc = detail.document;
  const { t, i18n } = useTranslation();
  const qc = useQueryClient();
  const published = doc.status === 'published';
  const q = useMyAttestation(doc.id, published);
  const lang = useReadingLanguage(doc.code, i18n.language === 'ar' ? 'ar' : 'en');
  const [modal, setModal] = useState<'ack' | 'decline' | 'quiz' | null>(null);
  const [justDone, setJustDone] = useState(false);
  const a = q.data;
  const open = !!a && ['assigned', 'in_progress', 'overdue'].includes(a.status);

  const setPanel = useCallback((p: AttestationPanel) => qc.setQueryData(panelKey(doc.id), p), [qc, doc.id]);
  const applyBeat = useCallback((r: ProgressResult) => qc.setQueryData<AttestationPanel | null>(panelKey(doc.id), (cur) => (cur ? mergeProgress(cur, r) : cur)), [qc, doc.id]);
  useReadProof(open ? a : null, doc.code, setPanel, applyBeat);

  if (!published) return null;
  if (q.isPending) return <Card className="xl:sticky xl:top-20"><div className="card-b"><Skeleton className="h-48 w-full" /></div></Card>;
  if (q.error) return <Card><ScreenState kind="error" traceId={q.error.traceId} onRetry={() => void q.refetch()} /></Card>;
  if (justDone) return <DoneCard />;
  if (!a || !open) return null;

  const r = a.requirements;
  const minSecs = r.minSeconds ?? 0;
  const secs = Math.min(a.progress.activeSeconds, minSecs);
  const total = a.progress.attachmentsTotal;
  const readyToAck = a.missing.length === 0;
  const takeQuiz = a.quiz.required && !a.quiz.passed;
  const Runner = quizRunner;

  return (
    <Card className="xl:sticky xl:top-20" data-testid="ack-panel" data-panel="att-ack">
      <div className="card-h">
        <span className="tile t-navy" aria-hidden><ShieldCheck className="ic" /></span>
        <div className="flex-1 min-w-0">
          <h2 className="card-title">{t('att.p.title')}</h2>
          <div className="card-sub"><DueLabel dueAt={a.dueAt} daysLeft={a.daysLeft} withDate /></div>
        </div>
      </div>
      <div className="card-b flex flex-col gap-4">
        {r.scroll && <ProofRow testId="rp-scroll" icon={Scroll} met={a.progress.scrollPct >= 98} label={t('att.p.scroll')} value={`${a.progress.scrollPct}%`} pct={a.progress.scrollPct} />}
        {minSecs > 0 && <ProofRow testId="rp-time" icon={Timer} met={a.progress.activeSeconds >= minSecs} label={t('att.p.time')} value={`${mmss(secs)} / ${mmss(minSecs)}`} pct={(secs / minSecs) * 100} />}
        {r.attachments && total > 0 && <ProofRow testId="rp-att" icon={Paperclip} met={a.progress.attachmentsOpened >= total} label={t('att.p.attachments')} value={`${a.progress.attachmentsOpened} / ${total}`} pct={(a.progress.attachmentsOpened / total) * 100} />}
        {a.quiz.required && (
          <div className="flex items-center gap-2 text-[12.5px] p-2.5 rounded-xl bg-[var(--surface-2)]" data-testid="rp-quiz">
            <ListChecks className="ic c-violet" aria-hidden /><span>{t('att.p.quiz', { mark: a.quiz.passMark })}</span>
            <Chip tone={a.quiz.passed ? 'green' : 'grey'} dot={false} className="ms-auto">{a.quiz.passed ? t('att.p.passed') : t('att.p.pending')}</Chip>
          </div>
        )}
        {a.missing.includes('training') && (
          <div className="flex items-center gap-2 text-[12.5px] p-2.5 rounded-xl bg-[var(--surface-2)]" data-testid="rp-training">
            <GraduationCap className="ic c-amber" aria-hidden /><span>{t('att.p.training')}</span>
            <Chip tone="grey" dot={false} className="ms-auto">{t('att.p.pending')}</Chip>
          </div>
        )}
        <Button variant="primary" size="lg" className="w-full" disabled={!readyToAck} icon={takeQuiz ? <ListChecks /> : <BadgeCheck />} onClick={() => setModal(takeQuiz ? 'quiz' : 'ack')} data-testid={takeQuiz ? 'take-quiz' : 'ack-open'}>
          {takeQuiz ? t('att.p.takeQuiz') : t('att.p.ack')}
        </Button>
        {!readyToAck && <p className="text-[11.5px] muted text-center" data-testid="rp-hint">{t('att.p.hint')}</p>}
        <Button variant="ghost" size="sm" className="c-danger" icon={<CircleX />} onClick={() => setModal('decline')} data-testid="decline-open">{t('att.p.decline')}</Button>
      </div>
      <AckModal open={modal === 'ack'} onOpenChange={(o) => setModal(o ? 'ack' : null)} a={a} code={doc.code} lang={lang}
        onDone={() => { setModal(null); setJustDone(true); void qc.invalidateQueries({ queryKey: ATT_KEY }); }}
        onStale={() => { setModal(null); void q.refetch(); }} />
      <DeclineModal open={modal === 'decline'} onOpenChange={(o) => setModal(o ? 'decline' : null)} id={a.id}
        onDone={() => { setModal(null); void qc.invalidateQueries({ queryKey: ATT_KEY }); }} />
      {Runner
        ? <Runner open={modal === 'quiz'} onOpenChange={(o) => setModal(o ? 'quiz' : null)} versionId={a.versionId} lang={lang}
          onPassed={() => { void q.refetch().then(() => setModal('ack')); }} onReview={() => window.scrollTo({ top: 0, behavior: 'smooth' })} />
        : (
          <Modal open={modal === 'quiz'} onOpenChange={(o) => setModal(o ? 'quiz' : null)} title={t('att.quiz.title')} closeLabel={t('hdr.close')} size="lg">
            <ScreenState kind="empty" title={t('att.quiz.unavailable')} description={t('att.quiz.unavailableD')} />
          </Modal>
        )}
    </Card>
  );
}

function ProofRow({ icon: Icon, met, label, value, pct, testId }: { icon: ComponentType<{ className?: string }>; met: boolean; label: string; value: string; pct: number; testId: string }) {
  const { t } = useTranslation();
  const w = Math.max(0, Math.min(100, pct));
  return (
    <div data-testid={testId} data-met={met}>
      <div className="flex justify-between text-[12.5px] mb-1.5">
        <span className="flex items-center gap-1.5">
          {met ? <CircleCheck className="ic c-success" aria-hidden /> : <Icon className="ic muted" aria-hidden />}
          <span>{label}</span>{met && <span className="sr-only">{t('att.p.met')}</span>}
        </span>
        <span className="font-semibold num" dir="ltr">{value}</span>
      </div>
      <div className="bar" role="progressbar" aria-label={label} aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.round(w)}>
        <span className={cn(met && 'bg-success')} style={{ width: `${w}%` }} />
      </div>
    </div>
  );
}

function DoneCard() {
  const { t } = useTranslation();
  return (
    <Card data-testid="ack-done">
      <div className="card-b text-center">
        <ScreenState kind="success" title={t('att.done.title')} description={t('att.done.desc')}
          action={<Link to="/$page" params={{ page: 'acknowledgments' }} className="btn btn-secondary btn-sm"><BadgeCheck className="ic" aria-hidden />{t('nav.acknowledgments')}</Link>} />
      </div>
    </Card>
  );
}

/**
 * Read-proof tracking for one open request:
 * - opens the request once (assigned → in progress);
 * - heartbeat every 15 s, counted only while the tab is visible;
 * - the furthest point reached in the clause list ([data-testid="doc-content"]), sent with the next beat (at once when it reaches the end);
 * - attachment opens from the Attachments tab.
 * The server is the source of truth: the open reply replaces the panel, each beat's reply is merged into it.
 */
function useReadProof(a: AttestationPanel | null, code: string, setPanel: (p: AttestationPanel) => void, applyBeat: (r: ProgressResult) => void) {
  const id = a?.id;
  const needsScroll = !!a?.requirements.scroll;
  const scrollSent = useRef(a?.progress.scrollPct ?? 0);
  const scrollSeen = useRef(0);
  const opened = useRef(false);
  const latest = useRef(setPanel);
  latest.current = setPanel;
  const beat = useRef(applyBeat);
  beat.current = applyBeat;

  useEffect(() => {
    if (!id) return;
    scrollSent.current = Math.max(scrollSent.current, a?.progress.scrollPct ?? 0);
  }, [id, a?.progress.scrollPct]);

  useEffect(() => {
    if (!id) return;
    let stopped = false;
    const post = async (body: Record<string, unknown>) => {
      try {
        const r = await api.post<ProgressResult>(`/att/${id}/progress`, body);
        if (!stopped && r) beat.current(r);
      } catch { /* a missed beat is retried by the next one */ }
    };
    if (!opened.current) {
      opened.current = true;
      void api.post<AttestationPanel>(`/att/${id}/open`, {}).then((p) => { if (!stopped && p) latest.current(p); }).catch(() => undefined);
    }

    // Visible, focused time.
    let active = 0;
    const visible = () => document.visibilityState === 'visible';
    const tick = setInterval(() => {
      if (visible()) active += 1;
      if (active >= BEAT_SECONDS) {
        const delta = active;
        active = 0;
        const s = scrollSeen.current > scrollSent.current ? scrollSeen.current : undefined;
        if (s !== undefined) scrollSent.current = s;
        void post({ activeSecondsDelta: delta, ...(s !== undefined ? { scrollPct: s } : {}) });
      }
    }, 1000);

    // Furthest point reached in the clause list.
    const measure = () => {
      if (!needsScroll) return;
      const el = document.querySelector('[data-testid="doc-content"]');
      if (!el) return;
      const r = el.getBoundingClientRect();
      const seen = r.height <= 0 ? 0 : Math.round(((window.innerHeight - r.top) / r.height) * 100);
      const pct = Math.max(0, Math.min(100, seen));
      if (pct > scrollSeen.current) scrollSeen.current = pct;
      if (scrollSeen.current >= 98 && scrollSent.current < 98) {
        scrollSent.current = scrollSeen.current;
        void post({ scrollPct: scrollSeen.current });
      }
    };
    window.addEventListener('scroll', measure, { passive: true });
    const first = setTimeout(measure, 600);
    const unsub = onAttachmentOpened((c, fileId) => { if (c === code) void post({ attachmentOpened: fileId }); });
    return () => { stopped = true; clearInterval(tick); clearTimeout(first); window.removeEventListener('scroll', measure); unsub(); };
  }, [id, code, needsScroll]);
}

function AckModal({ open, onOpenChange, a, code, lang, onDone, onStale }: {
  open: boolean; onOpenChange: (o: boolean) => void; a: AttestationPanel; code: string; lang: 'en' | 'ar'; onDone: () => void; onStale: () => void;
}) {
  const { t } = useTranslation();
  const onError = useApiErrorToast();
  const [agree, setAgree] = useState(false);
  const [busy, setBusy] = useState(false);
  useEffect(() => { if (open) setAgree(false); }, [open]);
  const st = a.statements.find((s) => s.language === lang) ?? a.statements[0];
  const submit = async () => {
    if (!st) return;
    setBusy(true);
    try {
      await api.post(`/att/${a.id}/acknowledge`, { language: st.language, statementHash: st.hash, agree: true });
      toast.success(t('att.ack.toast'));
      onDone();
    } catch (e) {
      onError(e);
      if (e instanceof ApiError && ['statement_changed', 'version_superseded', 'read_proof_not_met', 'quiz_not_passed', 'training_not_completed'].includes(e.code ?? '')) onStale();
    } finally { setBusy(false); }
  };
  return (
    <Modal open={open} onOpenChange={onOpenChange} title={t('att.ack.title')} closeLabel={t('hdr.close')}
      description={<span><span dir="ltr" className="font-mono">{code} · {a.versionLabel}</span> · {t(`att.lang.${st?.language ?? lang}`)}</span>}
      footer={<>
        <Button variant="secondary" onClick={() => onOpenChange(false)}>{t('common.cancel')}</Button>
        <Button variant="success" icon={<BadgeCheck />} disabled={!agree || busy || !st} onClick={() => void submit()} data-testid="ack-submit">{t('att.p.ack')}</Button>
      </>}>
      <div className="flex flex-col gap-4" data-testid="ack-modal">
        <blockquote className="p-4 rounded-xl bg-[var(--surface-2)] text-[14px] leading-relaxed" lang={st?.language} dir={st?.language === 'ar' ? 'rtl' : 'ltr'} data-testid="ack-statement">{st?.text}</blockquote>
        <div className="grid grid-cols-2 gap-3">
          {a.quiz.required && <div className="p-3 rounded-xl border border-[var(--border)]"><div className="text-[11.5px] muted">{t('att.ack.quizScore')}</div><div className="font-bold num mt-1">{a.quiz.score != null ? `${a.quiz.score}%` : '—'}</div></div>}
          <div className="p-3 rounded-xl border border-[var(--border)]"><div className="text-[11.5px] muted">{t('att.ack.recorded')}</div><div className="font-semibold text-[13px] mt-1">{t('att.ack.recordedD')}</div></div>
        </div>
        <Checkbox label={t('att.ack.agree')} checked={agree} onChange={(e) => setAgree(e.target.checked)} data-testid="ack-agree" />
      </div>
    </Modal>
  );
}

function DeclineModal({ open, onOpenChange, id, onDone }: { open: boolean; onOpenChange: (o: boolean) => void; id: string; onDone: () => void }) {
  const { t } = useTranslation();
  const onError = useApiErrorToast();
  const [reason, setReason] = useState('');
  const [error, setError] = useState<string | undefined>();
  const [busy, setBusy] = useState(false);
  useEffect(() => { if (open) { setReason(''); setError(undefined); } }, [open]);
  const submit = async () => {
    if (reason.trim().length < 10) { setError(t('att.decline.short')); return; }
    setBusy(true);
    try {
      await api.post(`/att/${id}/decline`, { reason: reason.trim() });
      toast.success(t('att.decline.toast'));
      onDone();
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  return (
    <Modal open={open} onOpenChange={onOpenChange} title={t('att.decline.title')} description={t('att.decline.sub')} closeLabel={t('hdr.close')}
      footer={<>
        <Button variant="secondary" onClick={() => onOpenChange(false)}>{t('common.cancel')}</Button>
        <Button variant="danger" icon={<CircleX />} disabled={busy} onClick={() => void submit()} data-testid="decline-submit">{t('att.decline.button')}</Button>
      </>}>
      <Field label={t('att.decline.reason')} required help={t('att.decline.help')} error={error}>
        {(fid, describedBy) => <Textarea id={fid} aria-describedby={describedBy} rows={4} value={reason} invalid={!!error} maxLength={2000}
          placeholder={t('att.decline.ph')} onChange={(e) => { setReason(e.target.value); setError(undefined); }} data-testid="decline-reason" />}
      </Field>
    </Modal>
  );
}

/** "Opened" / "Not opened" on each attachment row, when the reader's open request asks for attachments. */
export function AttachmentOpenedBadge({ documentId, fileId }: { documentId: string; fileId: string }) {
  const { t } = useTranslation();
  const q = useMyAttestation(documentId);
  const a = q.data;
  if (!a || !a.requirements.attachments || !['assigned', 'in_progress', 'overdue'].includes(a.status)) return null;
  const item = a.requirements.attachmentList.find((x) => x.id === fileId);
  if (!item) return null;
  return <Chip tone={item.opened ? 'green' : 'grey'} data-testid="att-opened" data-opened={item.opened}>{item.opened ? t('att.p.opened') : t('att.p.notOpened')}</Chip>;
}
