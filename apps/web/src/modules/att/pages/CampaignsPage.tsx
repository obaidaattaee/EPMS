import { useEffect, useMemo, useState } from 'react';
import { Link, useNavigate, useSearch } from '@tanstack/react-router';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { BellRing, CalendarClock, CheckCheck, Download, FileSignature, Flag, Gauge, Megaphone, Plus, Rocket, Search, Upload, X } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { ApiError, api, useApiQuery } from '@epms/api-client';
import { perm } from '@epms/permissions';
import {
  Button, Callout, Card, CardHeader, Checkbox, Field, IconButton, Input, KpiSkeleton, KpiTile, Modal, Popover, ProgressBar, RadioCards, Ring, ScreenState, Select,
  Skeleton, StackedBar, TableSkeleton, Textarea, toast,
} from '@epms/ui';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import { useFmt } from '../../adm/components';
import { FileRejectedError, download, uploadScanned } from '../../adm/lib';
import { PeoplePicker } from '../../authoring/components';
import { useSession } from '../../../lib/session';
import { RuleRow } from '../../pub/audience';
import { MASS_THRESHOLD, emptyLine, lineComplete, useNum } from '../../pub/lib';
import type { AudienceLine, AudienceOptions, AudiencePreview } from '../../pub/types';
import { ATT_KEY, pctColor, pctTone } from '../lib';
import type { CampaignCard, CampaignList, EligibleDocument } from '../types';

const LIST_KEY = [...ATT_KEY, 'campaigns'] as const;

/** Campaigns (M10 §7.3): KPIs, active cards, all campaigns, New campaign; `?modal=offline` opens Record offline acknowledgment (§7.6). */
export function CampaignsPage() {
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const num = useNum();
  const onError = useApiErrorToast();
  const navigate = useNavigate();
  const search = useSearch({ from: '/$page' });
  const q = useApiQuery<CampaignList>(LIST_KEY, '/att/campaigns');
  const [needle, setNeedle] = useState('');
  const [creating, setCreating] = useState(false);
  const setModal = (m?: string) => void navigate({ to: '/$page', params: { page: 'campaigns' }, search: m ? { modal: m } : {}, replace: true });
  const k = q.data?.kpis;
  const active = (q.data?.items ?? []).filter((c) => c.status === 'active');
  const rows = useMemo(() => {
    const n = needle.trim().toLowerCase();
    return (q.data?.items ?? []).filter((c) => !n || [c.nameEn, c.nameAr].some((x) => x?.toLowerCase().includes(n)));
  }, [q.data, needle]);

  const remind = async (c: CampaignCard) => {
    try {
      const r = await api.post<{ sent: number }>(`/att/campaigns/${c.id}/remind`, {});
      toast.success(t('att.cp.reminded', { count: r.sent }));
    } catch (e) { onError(e); }
  };
  const exportOne = async (c: CampaignCard) => {
    try { await download(`/att/export?scope=campaign&id=${c.id}&format=csv`, `campaign-${c.nameEn.replace(/[^\w-]+/g, '-').toLowerCase()}.csv`); } catch (e) { onError(e); }
  };
  // upIsBad: for overdue counts an increase is bad news, so the colour follows the meaning, not the arrow.
  const trend = (v: number, upIsBad = false) => ({
    dir: v > 0 ? 'up' as const : v < 0 ? 'down' as const : 'flat' as const, text: `${v > 0 ? '+' : v < 0 ? '−' : ''}${num(Math.abs(v))}`,
    tone: upIsBad && v !== 0 ? (v > 0 ? 'bad' as const : 'good' as const) : undefined,
  });

  return (
    <div className="page">
      <div className="page-h">
        <div><h2 className="page-title">{t('nav.campaigns')}</h2><p className="page-sub">{t('att.cp.sub')}</p></div>
        {q.data?.canManage && (
          <div className="flex gap-2">
            <Button variant="secondary" icon={<FileSignature />} onClick={() => setModal('offline')} data-testid="offline-open">{t('att.offline.button')}</Button>
            <Button variant="primary" icon={<Plus />} onClick={() => setCreating(true)} data-testid="new-campaign">{t('att.cp.new')}</Button>
          </div>
        )}
      </div>
      <div className="grid grid-cols-2 lg:grid-cols-4 gap-4" data-testid="cp-kpis">
        {q.isPending || !k ? [0, 1, 2, 3].map((i) => <KpiSkeleton key={i} />) : (
          <>
            <KpiTile label={t('att.cp.k.active')} value={num(k.active)} icon={<Megaphone />} tone="navy" />
            <KpiTile label={t('att.cp.k.ack')} value={num(k.acknowledgedActive)} icon={<CheckCheck />} tone="green" trend={trend(k.acknowledgedTrend)} spark={k.sparkline.length > 1 ? k.sparkline : undefined} />
            <KpiTile label={t('att.cp.k.avg')} value={`${k.averagePct}%`} icon={<Gauge />} tone="sky" />
            <KpiTile label={t('att.cp.k.overdue')} value={num(k.overduePeople)} icon={<Flag />} tone="red" trend={trend(k.overdueTrend, true)} />
          </>
        )}
      </div>

      {q.error ? <Card className="mt-4"><ScreenState kind="error" traceId={q.error.traceId} onRetry={() => void q.refetch()} /></Card> : (
        <>
          <h3 className="sr-only">{t('att.cp.active')}</h3>
          <div className="grid md:grid-cols-2 xl:grid-cols-3 gap-4 mt-4" data-testid="cp-cards">
            {q.isPending ? [0, 1, 2].map((i) => <Card key={i}><div className="card-b"><Skeleton className="h-28 w-full" /></div></Card>)
              : active.map((c) => <ActiveCard key={c.id} c={c} />)}
          </div>
          <Card className="mt-4">
            <CardHeader title={t('att.cp.all')} />
            <div className="toolbar px-4 py-3 border-b border-[var(--border)]">
              <div className="relative max-w-sm w-full">
                <Search className="ic absolute top-1/2 -translate-y-1/2 start-3 muted pointer-events-none" aria-hidden />
                <Input type="search" value={needle} onChange={(e) => setNeedle(e.target.value)} placeholder={t('att.cp.search')} aria-label={t('att.cp.search')} className="ps-9" />
              </div>
            </div>
            {q.isPending ? <TableSkeleton rows={4} cols={6} /> : rows.length === 0 ? (
              <ScreenState kind="empty" title={needle ? t('att.cp.noMatch') : t('att.cp.empty')} description={needle ? undefined : t('att.cp.emptyD')} />
            ) : (
              <div className="tbl-wrap">
                <table className="tbl" data-testid="cp-table">
                  <thead><tr>
                    <th>{t('att.col.name')}</th><th className="hidden md:table-cell">{t('att.col.documents')}</th><th className="hidden md:table-cell">{t('att.col.audience')}</th>
                    <th>{t('att.col.due')}</th><th>{t('att.col.progress')}</th><th>{t('att.col.status')}</th><th><span className="sr-only">{t('common.actions')}</span></th>
                  </tr></thead>
                  <tbody>
                    {rows.map((c) => (
                      <tr key={c.id} data-testid="cp-row" data-id={c.id}>
                        <td><Link to="/campaigns/$id" params={{ id: c.id }} className="strong hover:underline">{L(c.nameEn, c.nameAr)}</Link></td>
                        <td className="hidden md:table-cell num">{num(c.documents)}</td>
                        <td className="hidden md:table-cell num">{num(c.people)}</td>
                        <td className="text-[13px]">{c.kind === 'rolling' ? t('att.cp.rolling') : c.dueOn ? fmt.day(c.dueOn) : '—'}</td>
                        <td className="min-w-[140px]"><div className="flex items-center gap-2"><div className="flex-1"><ProgressBar value={c.pct} tone={pctTone(c.pct)} label={L(c.nameEn, c.nameAr)} /></div><span className="num text-[12.5px] font-semibold">{c.pct}%</span></div></td>
                        <td><CampaignStatus status={c.status} /></td>
                        <td className="text-end whitespace-nowrap">
                          {q.data.canManage && c.status === 'active' && <IconButton label={t('att.cp.remind', { name: L(c.nameEn, c.nameAr) })} onClick={() => void remind(c)} data-testid="cp-remind"><BellRing /></IconButton>}
                          <IconButton label={t('att.cp.export', { name: L(c.nameEn, c.nameAr) })} onClick={() => void exportOne(c)}><Download /></IconButton>
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </Card>
        </>
      )}
      {creating && <NewCampaignModal onClose={() => setCreating(false)} />}
      {search.modal === 'offline' && q.data?.canManage && <OfflineModal onClose={() => setModal()} />}
    </div>
  );
}

export function CampaignStatus({ status }: { status: CampaignCard['status'] }) {
  const { t } = useTranslation();
  const tone = status === 'active' ? 'sky' : status === 'completed' ? 'green' : 'slate';
  return <span className={`chip chip-${tone}`} data-testid="cp-status">{t(`att.cp.status.${status}`)}</span>;
}

function ActiveCard({ c }: { c: CampaignCard }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const num = useNum();
  const s = c.stack;
  const tot = Math.max(1, s.total);
  return (
    <Link to="/campaigns/$id" params={{ id: c.id }} className="card lift p-4 flex gap-4 items-center hover:no-underline" data-testid="cp-card">
      <Ring value={c.pct} size={96} stroke={10} color={pctColor(c.pct)} label={t('att.cp.ringLabel', { pct: c.pct })}><span className="font-bold num text-[20px]">{c.pct}%</span></Ring>
      <div className="min-w-0 flex-1">
        <div className="strong truncate">{L(c.nameEn, c.nameAr)}</div>
        <div className="text-[12px] muted">{t('att.cp.meta', { docs: num(c.documents), n: num(c.people), count: c.people })}</div>
        <div className="text-[12px] mt-1 flex items-center gap-1.5 text-2"><CalendarClock className="ic" aria-hidden />{c.kind === 'rolling' ? t('att.cp.rollingD') : c.dueOn ? t('att.cp.dueOn', { date: fmt.day(c.dueOn) }) : ''}</div>
        <div className="mt-2">
          <StackedBar label={t('att.cp.stack')} segments={[
            { value: (s.acknowledged / tot) * 100, tone: 'success', label: t('att.funnel.ack') },
            { value: (Math.max(0, s.readFully - s.acknowledged) / tot) * 100, tone: 'info', label: t('att.funnel.read') },
            { value: (Math.max(0, s.opened - s.readFully) / tot) * 100, tone: 'warning', label: t('att.funnel.opened') },
          ]} />
        </div>
      </div>
    </Link>
  );
}

/** A multi-select list of documents in a popover (not the native multi-select). */
function DocumentPicker({ docs, value, onChange, invalid, id }: { docs: EligibleDocument[]; value: string[]; onChange: (v: string[]) => void; invalid?: boolean; id: string }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const [open, setOpen] = useState(false);
  const [filter, setFilter] = useState('');
  const byId = new Map(docs.map((d) => [d.id, d]));
  const shown = docs.filter((d) => !filter || [d.code, d.titleEn, d.titleAr].some((x) => x?.toLowerCase().includes(filter.toLowerCase())));
  const toggle = (v: string) => onChange(value.includes(v) ? value.filter((x) => x !== v) : [...value, v]);
  return (
    <div className={`flex flex-wrap gap-1.5 p-2 rounded-xl border ${invalid ? 'border-[var(--danger)]' : 'border-[var(--border)]'}`} data-testid="cp-docs">
      {value.map((v) => {
        const d = byId.get(v);
        return (
          <span key={v} className="tag !bg-[var(--brand-soft)] c-brand inline-flex items-center gap-1" data-testid="cp-doc-chip">
            <span dir="ltr" className="font-mono">{d?.code}</span>
            <button type="button" className="opacity-70 hover:opacity-100" aria-label={t('att.cp.removeDoc', { code: d?.code ?? '' })} onClick={() => toggle(v)}><X className="w-3 h-3" aria-hidden /></button>
          </span>
        );
      })}
      <Popover open={open} onOpenChange={setOpen} label={t('att.cp.addDoc')} className="w-96"
        trigger={<button type="button" id={id} className="tag" data-testid="cp-doc-add">+ {t('att.cp.addDoc')}</button>}>
        <div className="flex flex-col gap-2 p-1">
          <Input inputSize="sm" placeholder={t('att.cp.docSearch')} aria-label={t('att.cp.docSearch')} value={filter} onChange={(e) => setFilter(e.target.value)} />
          <ul className="max-h-72 overflow-y-auto flex flex-col" data-testid="cp-doc-list">
            {shown.map((d) => (
              <li key={d.id}><Checkbox label={<span><span dir="ltr" className="font-mono text-[12px] muted me-2">{d.code}</span>{L(d.titleEn, d.titleAr)}</span>} checked={value.includes(d.id)} onChange={() => toggle(d.id)} /></li>
            ))}
            {shown.length === 0 && <li className="muted text-[12.5px] p-2">{t('att.cp.noDocs')}</li>}
          </ul>
        </div>
      </Popover>
    </div>
  );
}

function useDebounced<T>(value: T, ms: number) {
  const [v, setV] = useState(value);
  useEffect(() => { const h = setTimeout(() => setV(value), ms); return () => clearTimeout(h); }, [value, ms]);
  return v;
}

/** New campaign (M10 §7.3): names, documents, audience (M09 builder, compact) with the live count, fixed or rolling; mass confirmation above 500. */
function NewCampaignModal({ onClose }: { onClose: () => void }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const num = useNum();
  const navigate = useNavigate();
  const onError = useApiErrorToast();
  const docs = useApiQuery<{ items: EligibleDocument[] }>([...ATT_KEY, 'eligible'], '/att/campaigns/eligible-documents');
  const options = useApiQuery<AudienceOptions>([...ATT_KEY, 'audience-options'], '/att/campaigns/audience/options');
  const [nameEn, setNameEn] = useState('');
  const [nameAr, setNameAr] = useState('');
  const [docIds, setDocIds] = useState<string[]>([]);
  const [rules, setRules] = useState<AudienceLine[]>([emptyLine('include', 'all')]);
  const [people, setPeople] = useState<Record<string, string>>({});
  const [kind, setKind] = useState<'fixed' | 'rolling'>('fixed');
  const [dueOn, setDueOn] = useState('');
  const [rollingDays, setRollingDays] = useState('14');
  const [confirm, setConfirm] = useState(false);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const complete = rules.filter(lineComplete);
  const debounced = useDebounced(JSON.stringify(complete), 300);
  const preview = useQuery<AudiencePreview, ApiError>({
    queryKey: [...ATT_KEY, 'audience-preview', debounced],
    queryFn: () => api.post<AudiencePreview>('/att/campaigns/audience/preview', { rules: JSON.parse(debounced) }),
    enabled: complete.length > 0,
    placeholderData: (p) => p,
  });
  const count = preview.data?.total ?? 0;
  const mass = kind === 'fixed' && count > MASS_THRESHOLD;
  const deltas = new Map(complete.map((l, i) => [l, preview.data?.perRule[i]?.delta]));

  const submit = async () => {
    const e: Record<string, string> = {};
    if (nameEn.trim().length < 3) e.nameEn = t('att.cp.err.name');
    if (docIds.length === 0) e.docs = t('att.cp.err.docs');
    if (kind === 'fixed' && !dueOn) e.due = t('att.cp.err.due');
    if (kind === 'rolling' && !(Number(rollingDays) >= 1 && Number(rollingDays) <= 365)) e.days = t('att.cp.err.days');
    if (complete.length === 0 || count === 0) e.audience = t('att.cp.err.audience');
    if (mass && !confirm) e.confirm = t('att.cp.err.confirm');
    setErrors(e);
    if (Object.keys(e).length) return;
    setBusy(true);
    try {
      const card = await api.post<CampaignCard>('/att/campaigns', {
        nameEn: nameEn.trim(), nameAr: nameAr.trim() || null, documentIds: docIds, audience: complete, kind,
        dueOn: kind === 'fixed' ? dueOn : null, rollingDays: kind === 'rolling' ? Number(rollingDays) : null, massConfirm: mass ? count : null,
      });
      toast.success(t('att.cp.launched'));
      void qc.invalidateQueries({ queryKey: ATT_KEY });
      onClose();
      void navigate({ to: '/campaigns/$id', params: { id: card.id } });
    } catch (err) {
      if (err instanceof ApiError && err.code === 'mass_confirmation_required') setErrors({ confirm: t('att.cp.err.confirm') });
      else onError(err);
    } finally { setBusy(false); }
  };

  const today = new Date().toISOString().slice(0, 10);
  return (
    <Modal open onOpenChange={(o) => !o && onClose()} size="lg" title={t('att.cp.newTitle')} description={t('att.cp.newSub')} closeLabel={t('hdr.close')}
      footer={<>
        <Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button>
        <Button variant="primary" icon={<Rocket />} disabled={busy} onClick={() => void submit()} data-testid="cp-launch">{t('att.cp.launch')}</Button>
      </>}>
      <div className="flex flex-col gap-4" data-testid="cp-modal">
        <div className="grid md:grid-cols-2 gap-3">
          <Field label={t('att.cp.nameEn')} required error={errors.nameEn}>
            {(id, d) => <Input id={id} aria-describedby={d} dir="ltr" lang="en" value={nameEn} invalid={!!errors.nameEn} maxLength={200} onChange={(e) => setNameEn(e.target.value)} data-testid="cp-name-en" />}
          </Field>
          <Field label={t('att.cp.nameAr')} optionalLabel={t('common.optional')}>
            {(id, d) => <Input id={id} aria-describedby={d} dir="rtl" lang="ar" value={nameAr} maxLength={200} onChange={(e) => setNameAr(e.target.value)} data-testid="cp-name-ar" />}
          </Field>
        </div>
        <Field label={t('att.cp.documents')} required help={t('att.cp.documentsHelp')} error={errors.docs}>
          {(id) => docs.isPending ? <Skeleton className="h-10 w-full" /> : <DocumentPicker id={id} docs={docs.data?.items ?? []} value={docIds} onChange={setDocIds} invalid={!!errors.docs} />}
        </Field>
        <div className="flex flex-col gap-2">
          <div className="flex items-center justify-between">
            <span className="field-label">{t('att.cp.audience')}</span>
            <span className="text-[13px]" data-testid="cp-count" aria-live="polite">{preview.isFetching && !preview.data ? '…' : t('att.cp.people', { count, n: num(count) })}</span>
          </div>
          {options.data && rules.map((r, i) => (
            <RuleRow key={i} index={i} line={r} restricted={false} options={options.data} delta={deltas.get(r)} people={people}
              onPeople={(pid, label) => setPeople((p) => ({ ...p, [pid]: label }))}
              onChange={(l) => setRules(rules.map((x, j) => (j === i ? l : x)))} onRemove={() => setRules(rules.filter((_, j) => j !== i))} />
          ))}
          <Button size="sm" variant="secondary" className="self-start" icon={<Plus />} onClick={() => setRules([...rules, emptyLine('include', 'org_unit')])} data-testid="cp-add-rule">{t('pub.w.addRule')}</Button>
          {errors.audience && <p className="field-error" role="alert">{errors.audience}</p>}
        </div>
        <RadioCards name="cp-kind" label={t('att.cp.kind')} value={kind} onChange={(v) => setKind(v as 'fixed' | 'rolling')} columns={2} options={[
          { value: 'fixed', title: t('att.cp.fixed'), description: t('att.cp.fixedD'), icon: <CalendarClock /> },
          { value: 'rolling', title: t('att.cp.rollingT'), description: t('att.cp.rollingTD'), icon: <Megaphone /> },
        ]} />
        {kind === 'fixed' ? (
          <Field label={t('att.cp.dueDate')} required error={errors.due}>
            {(id, d) => <Input id={id} aria-describedby={d} type="date" min={today} value={dueOn} invalid={!!errors.due} onChange={(e) => setDueOn(e.target.value)} className="max-w-[220px]" data-testid="cp-due" />}
          </Field>
        ) : (
          <Field label={t('att.cp.days')} required help={t('att.cp.daysHelp')} error={errors.days}>
            {(id, d) => <Input id={id} aria-describedby={d} type="number" min={1} max={365} value={rollingDays} invalid={!!errors.days} onChange={(e) => setRollingDays(e.target.value)} className="max-w-[160px]" data-testid="cp-days" />}
          </Field>
        )}
        {mass && (
          <Callout icon={<Flag className="c-warning" />}>
            <div className="flex flex-col gap-2">
              <span>{t('att.cp.massWarn', { n: num(count) })}</span>
              <Checkbox label={t('att.cp.massConfirm', { n: num(count) })} checked={confirm} onChange={(e) => setConfirm(e.target.checked)} data-testid="cp-confirm" />
              {errors.confirm && <span className="field-error" role="alert">{errors.confirm}</span>}
            </div>
          </Callout>
        )}
      </div>
    </Modal>
  );
}

/** Record offline acknowledgment (M10 §7.6): person, document (current version), language, date signed, scanned evidence, note. */
function OfflineModal({ onClose }: { onClose: () => void }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const { can } = useSession();
  const docs = useApiQuery<{ items: EligibleDocument[] }>([...ATT_KEY, 'eligible'], '/att/campaigns/eligible-documents', { enabled: can(perm('att.manage_campaigns')) });
  const [userId, setUserId] = useState<string | null>(null);
  const [userLabel, setUserLabel] = useState<string | undefined>();
  const [docId, setDocId] = useState('');
  const [language, setLanguage] = useState<'en' | 'ar'>('en');
  const [signedOn, setSignedOn] = useState('');
  const [file, setFile] = useState<File | null>(null);
  const [note, setNote] = useState('');
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState<'idle' | 'scanning' | 'saving'>('idle');
  const today = new Date().toISOString().slice(0, 10);

  const submit = async () => {
    const e: Record<string, string> = {};
    if (!userId) e.user = t('att.offline.err.user');
    if (!docId) e.doc = t('att.offline.err.doc');
    if (!signedOn) e.signed = t('att.offline.err.signed');
    else if (signedOn > today) e.signed = t('att.offline.err.future');
    if (!file) e.file = t('att.offline.err.file');
    setErrors(e);
    if (Object.keys(e).length || !file) return;
    try {
      setBusy('scanning');
      const fileId = await uploadScanned(file, 'att');
      setBusy('saving');
      await api.post('/att/offline', { userId, documentId: docId, versionId: null, language, signedOn, evidenceFileId: fileId, note: note.trim() || null });
      toast.success(t('att.offline.toast'));
      void qc.invalidateQueries({ queryKey: ATT_KEY });
      onClose();
    } catch (err) {
      if (err instanceof FileRejectedError) setErrors({ file: t('att.offline.err.rejected') });
      else if (err instanceof ApiError && err.code === 'already_acknowledged') setErrors({ user: err.message });
      else onError(err);
    } finally { setBusy('idle'); }
  };

  return (
    <Modal open onOpenChange={(o) => !o && onClose()} title={t('att.offline.title')} description={t('att.offline.sub')} closeLabel={t('hdr.close')}
      footer={<>
        <Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button>
        <Button variant="primary" icon={<Upload />} disabled={busy !== 'idle'} onClick={() => void submit()} data-testid="offline-save">
          {busy === 'scanning' ? t('att.offline.scanning') : busy === 'saving' ? t('att.offline.saving') : t('att.offline.save')}
        </Button>
      </>}>
      <div className="flex flex-col gap-4" data-testid="offline-modal">
        <Field label={t('att.offline.person')} required error={errors.user}>
          {(id, d) => <PeoplePicker id={id} describedBy={d} value={userId} valueLabel={userLabel} invalid={!!errors.user} onChange={(v, label) => { setUserId(v); setUserLabel(label); }} />}
        </Field>
        <Field label={t('att.offline.document')} required help={t('att.offline.documentHelp')} error={errors.doc}>
          {(id, d) => <Select id={id} aria-describedby={d} value={docId} invalid={!!errors.doc} onChange={(e) => setDocId(e.target.value)} data-testid="offline-doc"
            options={[{ value: '', label: t('att.offline.choose') }, ...(docs.data?.items ?? []).map((x) => ({ value: x.id, label: `${x.code} · ${L(x.titleEn, x.titleAr)}` }))]} />}
        </Field>
        <div className="grid grid-cols-2 gap-3">
          <Field label={t('att.offline.language')} required>
            {(id, d) => <Select id={id} aria-describedby={d} value={language} onChange={(e) => setLanguage(e.target.value as 'en' | 'ar')}
              options={[{ value: 'en', label: t('att.lang.en') }, { value: 'ar', label: t('att.lang.ar') }]} />}
          </Field>
          <Field label={t('att.offline.signed')} required error={errors.signed}>
            {(id, d) => <Input id={id} aria-describedby={d} type="date" max={today} value={signedOn} invalid={!!errors.signed} onChange={(e) => setSignedOn(e.target.value)} data-testid="offline-signed" />}
          </Field>
        </div>
        <Field label={t('att.offline.evidence')} required help={t('att.offline.evidenceHelp')} error={errors.file}>
          {(id, d) => <Input id={id} aria-describedby={d} type="file" accept="application/pdf,image/png,image/jpeg" invalid={!!errors.file}
            onChange={(e) => setFile(e.target.files?.[0] ?? null)} data-testid="offline-file" />}
        </Field>
        <Field label={t('att.offline.note')} optionalLabel={t('common.optional')}>
          {(id, d) => <Textarea id={id} aria-describedby={d} rows={2} maxLength={1000} value={note} onChange={(e) => setNote(e.target.value)} />}
        </Field>
      </div>
    </Modal>
  );
}
