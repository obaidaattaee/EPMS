import { useEffect, useState } from 'react';
import { Link } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { AlertTriangle, ArchiveX, CalendarClock, Copy, Globe, MoreHorizontal, Send, Undo2 } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { ApiError, api, useApiQuery } from '@epms/api-client';
import { Button, Callout, Checkbox, Chip, DropdownMenu, Field, Input, Modal, Select, Textarea, toast } from '@epms/ui';
import { useApiErrorToast } from '../iam/lib';
import { absoluteTime } from '../ntf/lib';
import { useSession } from '../../lib/session';
import type { DocumentDetail } from '../lib/types';
import { MASS_THRESHOLD, PUB_KEY, bareVersion, reattestCount, useNum } from './lib';
import type { DocumentPubStatus, RetireResult } from './types';

const statusKey = (id: string) => [...PUB_KEY, 'status', id] as const;

/** "14:32" in the viewer's clock. */
const clock = (iso: string, lang: string) => new Intl.DateTimeFormat(lang === 'ar' ? 'ar-u-nu-latn' : 'en-GB', { hour: '2-digit', minute: '2-digit' }).format(new Date(iso));

/**
 * Document header actions (M09 §7.2): Publish (an approved version), Retire with a 10-minute undo, Withdraw in the more-menu, and the
 * "Retirement pending — undo until 14:32" chip, so undo stays possible after the toast is gone. The API checks pub.publish_retire itself.
 */
export function PublicationActions({ detail }: { detail: DocumentDetail }) {
  const { t, i18n } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const { me } = useSession();
  const id = detail.document.id;
  const status = useApiQuery<DocumentPubStatus>(statusKey(id), `/pub/documents/${id}/status`, { retry: false });
  const [retiring, setRetiring] = useState(false);
  const [withdrawing, setWithdrawing] = useState(false);
  const [cancelling, setCancelling] = useState(false);
  const s = status.data;
  const pending = s?.retirement && (s.retirement.state === 'pending' || s.retirement.state === 'scheduled') ? s.retirement : null;
  const open = pending?.state === 'pending' && new Date(pending.undoUntil) > new Date();

  // Re-read when the undo window closes so the chip turns into the committed state.
  useEffect(() => {
    if (!open || !pending) return;
    const ms = new Date(pending.undoUntil).getTime() - Date.now() + 1500;
    const h = setTimeout(() => { void qc.invalidateQueries({ queryKey: statusKey(id) }); void qc.invalidateQueries({ queryKey: ['lib', 'doc'] }); }, Math.max(1000, ms));
    return () => clearTimeout(h);
  }, [open, pending, qc, id]);

  const refresh = async () => {
    await Promise.all([qc.invalidateQueries({ queryKey: statusKey(id) }), qc.invalidateQueries({ queryKey: ['lib'] })]);
  };
  const undo = async (retirementId: string) => {
    try { await api.post(`/pub/retirements/${retirementId}/undo`); toast.success(t('pub.r.undone')); await refresh(); }
    catch (e) {
      if (e instanceof ApiError && e.code === 'undo_window_closed') { toast.error(t('pub.err.undo_window_closed')); await refresh(); }
      else onError(e);
    }
  };

  if (!s) return null;
  return (
    <>
      {pending && (
        <Chip tone="amber" icon={<CalendarClock />} data-testid="retire-pending">
          {open
            ? <>{t('pub.r.pending', { time: clock(pending.undoUntil, i18n.language) })} · <button type="button" className="underline font-semibold" onClick={() => void undo(pending.id)} data-testid="retire-undo">{t('pub.r.undo')}</button></>
            : t('pub.r.scheduled', { date: new Date(`${pending.effectiveOn}T00:00:00`).toLocaleDateString(i18n.language === 'ar' ? 'ar-u-nu-latn' : 'en-GB', { dateStyle: 'medium' }) })}
        </Chip>
      )}
      {pending?.state === 'scheduled' && s.canCancelRetirement && (
        <Button size="sm" variant="ghost" icon={<Undo2 />} onClick={() => setCancelling(true)} data-testid="retire-cancel">{t('pub.r.cancel')}</Button>
      )}
      {s.scheduled && <Chip tone="sky" icon={<CalendarClock />} data-testid="pub-scheduled">{t('pub.r.scheduledPub', { v: bareVersion(s.scheduled.versionLabel), when: absoluteTime(s.scheduled.effectiveAt, i18n.language, me?.tenant.timeZone) })}</Chip>}
      {s.canPublish && (
        <Link to="/documents/$code/publish" params={{ code: detail.document.code }} className="btn btn-primary btn-sm" data-testid="publish-btn">
          <Send className="ic flip-rtl" aria-hidden />{t('pub.publish')}
        </Link>
      )}
      {s.canRetire && (
        <Button size="sm" variant="ghost" className="c-danger" icon={<ArchiveX />} onClick={() => setRetiring(true)} data-testid="retire-btn">{t('pub.retire')}</Button>
      )}
      {s.canWithdraw && (
        <DropdownMenu trigger={<Button size="sm" variant="ghost" icon={<MoreHorizontal />} aria-label={t('pub.more')} data-testid="pub-more" />}
          sections={[{ items: [{ id: 'withdraw', label: t('pub.withdraw'), icon: <Undo2 />, onSelect: () => setWithdrawing(true) }] }]} />
      )}
      {retiring && <RetireModal detail={detail} affected={s.affected} onClose={() => setRetiring(false)} onDone={async (r) => {
        setRetiring(false);
        await refresh();
        toast.info(t('pub.r.toast'), { duration: 9000, undo: { label: t('pub.r.undo'), onUndo: () => void undo(r.retirementId) } });
      }} />}
      {cancelling && pending && <CancelRetirementModal retirementId={pending.id} onClose={() => setCancelling(false)}
        onDone={async () => { setCancelling(false); toast.success(t('pub.r.cancelled')); await refresh(); }} />}
      {withdrawing && <WithdrawModal detail={detail} onClose={() => setWithdrawing(false)} onDone={async () => { setWithdrawing(false); toast.success(t('pub.wd.done')); await refresh(); }} />}
    </>
  );
}

function RetireModal({ detail, affected, onClose, onDone }: { detail: DocumentDetail; affected: number; onClose: () => void; onDone: (r: RetireResult) => Promise<void> }) {
  const { t } = useTranslation();
  const num = useNum();
  const onError = useApiErrorToast();
  const today = new Date().toLocaleDateString('en-CA'); // the viewer's calendar day as YYYY-MM-DD (UTC would be yesterday late at night)
  const [reason, setReason] = useState('');
  const [effective, setEffective] = useState(today);
  const [confirm, setConfirm] = useState(false);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const mass = affected > MASS_THRESHOLD;
  const submit = async () => {
    setBusy(true); setErr(null);
    try {
      const r = await api.post<RetireResult>(`/pub/documents/${detail.document.id}/retire`, { reason: reason.trim(), effectiveOn: effective, massConfirm: mass ? affected : null });
      await onDone(r);
    } catch (e) {
      if (e instanceof ApiError && (e.status === 422 || e.status === 409)) setErr(t(`pub.err.${e.code}`, { defaultValue: e.message }));
      else onError(e);
    } finally { setBusy(false); }
  };
  return (
    <Modal open onOpenChange={(o) => !o && onClose()} title={t('pub.r.title')} description={t('pub.r.sub')} closeLabel={t('common.cancel')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button><Button variant="danger" icon={<ArchiveX />} loading={busy} disabled={!reason.trim() || !effective || (mass && !confirm)} onClick={() => void submit()} data-testid="retire-confirm">{t('pub.retire')}</Button></>}>
      <div className="flex flex-col gap-4" data-testid="retire-modal">
        <span className="tile t-red self-start" aria-hidden><ArchiveX className="ic" /></span>
        {err && <div data-testid="retire-error"><Callout icon={<AlertTriangle className="c-danger" />}>{err}</Callout></div>}
        <Field label={t('pub.r.reason')} required>{(id) => <Textarea id={id} rows={3} value={reason} placeholder={t('pub.r.reasonPh')} onChange={(e) => setReason(e.target.value)} data-testid="retire-reason" />}</Field>
        <Field label={t('pub.r.effective')} required>{(id) => <Input id={id} type="date" min={today} value={effective} onChange={(e) => setEffective(e.target.value)} data-testid="retire-date" />}</Field>
        {/* Nobody assigned: a neutral note, not a red warning (FS-M09-2). */}
        {affected === 0
          ? <div className="p-3 rounded-xl bg-[var(--surface-2)] text-[13px] muted" data-testid="retire-affected">{t('pub.r.affectedNone')}</div>
          : <div className="p-3 rounded-xl bg-[var(--danger-soft)] text-[13px] flex gap-2" data-testid="retire-affected">
              <AlertTriangle className="ic c-danger shrink-0" aria-hidden />
              <span>{t('pub.r.affected', { count: affected, n: num(affected) })}</span>
            </div>}
        {mass && <Checkbox className="text-[13px] font-semibold" label={t('pub.r.massC', { n: num(affected) })} checked={confirm} onChange={(e) => setConfirm(e.target.checked)} data-testid="retire-mass" />}
      </div>
    </Modal>
  );
}

/** Cancels a retirement already committed for a later effective day (the undo window is over); the reason is audited. */
function CancelRetirementModal({ retirementId, onClose, onDone }: { retirementId: string; onClose: () => void; onDone: () => Promise<void> }) {
  const { t } = useTranslation();
  const onError = useApiErrorToast();
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const submit = async () => {
    setBusy(true); setErr(null);
    try { await api.post(`/pub/retirements/${retirementId}/cancel`, { reason: reason.trim() }); await onDone(); }
    catch (e) {
      if (e instanceof ApiError && (e.status === 422 || e.status === 409)) setErr(t(`pub.err.${e.code}`, { defaultValue: e.message }));
      else onError(e);
    } finally { setBusy(false); }
  };
  return (
    <Modal open onOpenChange={(o) => !o && onClose()} title={t('pub.r.cancelT')} description={t('pub.r.cancelD')} closeLabel={t('common.cancel')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button><Button variant="primary" loading={busy} disabled={!reason.trim()} onClick={() => void submit()} data-testid="retire-cancel-confirm">{t('pub.r.cancel')}</Button></>}>
      <div className="flex flex-col gap-4" data-testid="retire-cancel-modal">
        {err && <Callout icon={<AlertTriangle className="c-danger" />}>{err}</Callout>}
        <Field label={t('pub.r.reason')} required>{(id) => <Textarea id={id} rows={3} value={reason} onChange={(e) => setReason(e.target.value)} data-testid="retire-cancel-reason" />}</Field>
      </div>
    </Modal>
  );
}

function WithdrawModal({ detail, onClose, onDone }: { detail: DocumentDetail; onClose: () => void; onDone: () => Promise<void> }) {
  const { t } = useTranslation();
  const onError = useApiErrorToast();
  const [reason, setReason] = useState('');
  const [to, setTo] = useState('approved');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const submit = async () => {
    setBusy(true); setErr(null);
    try { await api.post(`/pub/documents/${detail.document.id}/withdraw`, { reason: reason.trim(), toStatus: to }); await onDone(); }
    catch (e) {
      if (e instanceof ApiError && (e.status === 422 || e.status === 409)) setErr(t(`pub.err.${e.code}`, { defaultValue: e.message }));
      else onError(e);
    } finally { setBusy(false); }
  };
  return (
    <Modal open onOpenChange={(o) => !o && onClose()} title={t('pub.wd.title')} description={t('pub.wd.sub')} closeLabel={t('common.cancel')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button><Button variant="danger" icon={<Undo2 />} loading={busy} disabled={!reason.trim()} onClick={() => void submit()} data-testid="withdraw-confirm">{t('pub.withdraw')}</Button></>}>
      <div className="flex flex-col gap-4" data-testid="withdraw-modal">
        {err && <Callout icon={<AlertTriangle className="c-danger" />}>{err}</Callout>}
        <Field label={t('pub.r.reason')} required>{(id) => <Textarea id={id} rows={3} value={reason} onChange={(e) => setReason(e.target.value)} data-testid="withdraw-reason" />}</Field>
        <Field label={t('pub.wd.to')}>{(id) => <Select id={id} value={to} onChange={(e) => setTo(e.target.value)} data-testid="withdraw-to"
          options={[{ value: 'approved', label: t('pub.wd.toApproved') }, { value: 'draft', label: t('pub.wd.toDraft') }]} />}</Field>
      </div>
    </Modal>
  );
}

/** Side card (PUB-07, flag pub.public): the public link of a Public document in force, with an embed snippet. */
export function PublicLinkPanel({ detail }: { detail: DocumentDetail }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const id = detail.document.id;
  const status = useApiQuery<DocumentPubStatus>(statusKey(id), `/pub/documents/${id}/status`, { retry: false });
  const [busy, setBusy] = useState(false);
  const s = status.data;
  if (!s) return null;
  const link = s.publicLink;
  const absolute = link ? `${window.location.origin}${link.url}` : '';
  const act = async (fn: () => Promise<unknown>) => {
    setBusy(true);
    try { await fn(); await qc.invalidateQueries({ queryKey: statusKey(id) }); }
    catch (e) {
      if (e instanceof ApiError && (e.status === 422 || e.status === 409)) toast.error(t(`pub.err.${e.code}`, { defaultValue: e.message }));
      else onError(e);
    } finally { setBusy(false); }
  };
  const copy = async (text: string) => { try { await navigator.clipboard.writeText(text); toast.success(t('lib.doc.linkCopied')); } catch { toast.error(t('dk.toastErr')); } };
  if (!link && !s.publicAllowed) return <p className="text-[12.5px] muted" data-testid="public-na">{t('pub.pl.notPublic')}</p>;
  return (
    <div className="flex flex-col gap-3 text-[12.5px]" data-testid="public-link">
      {link ? (
        <>
          <a href={link.url} target="_blank" rel="noreferrer" className="c-brand break-all font-mono" dir="ltr">{absolute}</a>
          <div className="flex gap-2">
            <Button size="sm" variant="secondary" icon={<Copy />} onClick={() => void copy(absolute)}>{t('pub.pl.copy')}</Button>
            <Button size="sm" variant="secondary" icon={<Copy />} onClick={() => void copy(`<iframe src="${absolute}?embed=1" title="${detail.document.code}" style="width:100%;height:600px;border:0"></iframe>`)}>{t('pub.pl.embed')}</Button>
            <Button size="sm" variant="ghost" className="c-danger" loading={busy} onClick={() => void act(() => api.delete(`/pub/documents/${id}/public-link`))} data-testid="public-disable">{t('pub.pl.disable')}</Button>
          </div>
        </>
      ) : (
        <Button size="sm" variant="secondary" icon={<Globe />} loading={busy} onClick={() => void act(() => api.post(`/pub/documents/${id}/public-link`, {}))} data-testid="public-create">{t('pub.pl.create')}</Button>
      )}
    </div>
  );
}

/**
 * Approval task context (G-M08-7, M08 §7.4): "2,480 people to re-attest" for a major change, from the audience of the publication in force.
 * Hidden for minor changes, unpublished documents and people who can't read the publication status.
 */
export function ReattestContext({ documentId, changeClass }: { documentId: string; changeClass?: string | null }) {
  const { t } = useTranslation();
  const num = useNum();
  const major = changeClass === 'major';
  const q = useApiQuery<DocumentPubStatus>(statusKey(documentId), `/pub/documents/${documentId}/status`, { retry: false, enabled: major });
  const n = reattestCount(changeClass, q.data?.current?.audience);
  if (n === null) return null;
  return (
    <div className="mt-4 p-4 rounded-2xl border border-[var(--border)] inline-block min-w-[200px]" data-testid="reattest">
      <div className="text-[24px] font-bold num c-violet">{num(n)}</div>
      <div className="text-[12px] muted">{t('pub.reattest', { count: n })}</div>
    </div>
  );
}
