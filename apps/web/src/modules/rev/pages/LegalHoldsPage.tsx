import { useMemo, useState } from 'react';
import { useNavigate, useSearch } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { Archive, Info, LockKeyhole, LockKeyholeOpen, Plus, Search, ShieldOff, TriangleAlert } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { ApiError, api, useApiQuery } from '@epms/api-client';
import {
  Avatar, Button, Callout, Card, CardHeader, Chip, Field, IconButton, Input, KpiSkeleton, KpiTile, Modal, PillTabs, ScreenState, Select, TableSkeleton, Textarea, toast,
} from '@epms/ui';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import { useFmt } from '../../adm/components';
import { useNum } from '../../pub/lib';
import type { DocumentTypeDto, OrgUnitDto } from '../../adm/types';
import { REV_KEY } from '../lib';
import type { HoldList, HoldScope, LegalHold } from '../types';

const HOLDS_KEY = [...REV_KEY, 'holds'] as const;
/** The server's minimum for a release (and a placement) reason. */
const REASON_MIN = 10;

/** Legal holds (M13 §7.5, REV-05): KPIs, holds with their scope and preserved items, Place hold and Release (Compliance only, audited). */
export function LegalHoldsPage() {
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const num = useNum();
  const navigate = useNavigate();
  const search = useSearch({ from: '/$page' }) as { modal?: string };
  const q = useApiQuery<HoldList>(HOLDS_KEY, '/reviews/legal-holds');
  const [filter, setFilter] = useState<'active' | 'released' | 'all'>('active');
  const [needle, setNeedle] = useState('');
  const [releasing, setReleasing] = useState<LegalHold | null>(null);
  const setModal = (m?: string) => void navigate({ to: '/$page', params: { page: 'legal-holds' }, search: m ? { modal: m } : {}, replace: true });
  const k = q.data?.kpis;
  const rows = useMemo(() => {
    const n = needle.trim().toLowerCase();
    return (q.data?.items ?? []).filter((h) => filter === 'all' || (filter === 'active') === h.active)
      .filter((h) => !n || [h.nameEn, h.nameAr, h.matterRef, h.scopeRef].some((x) => x?.toLowerCase().includes(n)));
  }, [q.data, filter, needle]);

  return (
    <div className="page">
      <div className="page-h">
        <div><h2 className="page-title">{t('nav.legal-holds')}</h2><p className="page-sub">{t('rev.h.sub')}</p></div>
        {q.data?.canManage && <Button variant="primary" icon={<Plus />} onClick={() => setModal('place')} data-testid="hold-place">{t('rev.h.place')}</Button>}
      </div>
      <div className="mb-4"><Callout icon={<Info className="c-brand" />}><b>{t('rev.h.infoT')}</b> {t('rev.h.infoD')}</Callout></div>
      <div className="grid grid-cols-2 lg:grid-cols-4 gap-4" data-testid="hold-kpis">
        {q.isPending || !k ? [0, 1, 2, 3].map((i) => <KpiSkeleton key={i} />) : (
          <>
            <KpiTile label={t('rev.h.k.active')} value={num(k.active)} icon={<LockKeyhole />} tone="red" />
            <KpiTile label={t('rev.h.k.items')} value={num(k.itemsPreserved)} icon={<Archive />} tone="navy" />
            <KpiTile label={t('rev.h.k.skipped')} value={num(k.purgesSkipped)} icon={<ShieldOff />} tone="amber" />
            <KpiTile label={t('rev.h.k.released')} value={num(k.releasedThisYear)} icon={<LockKeyholeOpen />} tone="navy" />
          </>
        )}
      </div>
      <Card className="mt-4">
        <CardHeader icon={<LockKeyhole />} title={t('rev.h.all')} count={`· ${num(rows.length)}`} subtitle={t('rev.h.allD')}
          actions={<PillTabs label={t('rev.h.filter')} value={filter} onChange={(v) => setFilter(v as typeof filter)}
            items={(['active', 'released', 'all'] as const).map((f) => ({ id: f, label: t(`rev.h.f.${f}`), testId: `hold-f-${f}` }))} />} />
        <div className="toolbar px-4 py-3 border-b border-[var(--border)]">
          <div className="relative max-w-sm w-full">
            <Search className="ic absolute top-1/2 -translate-y-1/2 start-3 muted pointer-events-none" aria-hidden />
            <Input type="search" value={needle} onChange={(e) => setNeedle(e.target.value)} placeholder={t('rev.h.search')} aria-label={t('rev.h.search')} className="ps-9" />
          </div>
        </div>
        {q.error ? <ScreenState kind="error" traceId={q.error.traceId} onRetry={() => void q.refetch()} />
          : q.isPending ? <TableSkeleton rows={4} cols={6} />
            : rows.length === 0 ? <ScreenState kind="empty" title={t('rev.h.emptyT')} description={t('rev.h.emptyD')} />
              : (
                <div className="tbl-wrap">
                  <table className="tbl" data-testid="hold-table">
                    <thead><tr>
                      <th>{t('rev.h.col.hold')}</th><th className="hidden md:table-cell">{t('rev.h.col.scope')}</th><th className="hidden lg:table-cell">{t('rev.h.col.by')}</th>
                      <th className="hidden md:table-cell">{t('rev.h.col.at')}</th><th className="num">{t('rev.h.col.items')}</th><th>{t('rev.h.col.status')}</th>
                      <th><span className="sr-only">{t('common.actions')}</span></th>
                    </tr></thead>
                    <tbody>
                      {rows.map((h) => (
                        <tr key={h.id} data-testid="hold-row" data-active={h.active}>
                          <td className="max-w-[300px]"><div className="strong truncate">{L(h.nameEn, h.nameAr)}</div>{h.matterRef && <div className="id">{h.matterRef}</div>}</td>
                          <td className="hidden md:table-cell"><span className="tag">{t(`rev.h.scope.${h.scopeType}`)}{h.scopeRef && <>: <span className="ltr">{L(h.scopeNameEn ?? h.scopeRef, h.scopeNameAr)}</span></>}</span></td>
                          <td className="hidden lg:table-cell">{h.placedBy && <div className="flex items-center gap-2"><Avatar size="sm" name={L(h.placedBy.nameEn, h.placedBy.nameAr)} seed={h.placedBy.id} /><span className="text-[13px]">{L(h.placedBy.nameEn, h.placedBy.nameAr)}</span></div>}</td>
                          <td className="hidden md:table-cell text-[13px]">{fmt.day(h.placedAt)}</td>
                          <td className="num strong">{num(h.itemsHeld)}</td>
                          <td>
                            <Chip tone={h.active ? 'red' : 'slate'}>{t(h.active ? 'rev.h.s.active' : 'rev.h.s.released')}</Chip>
                            {!h.active && h.releasedAt && <div className="text-[11.5px] muted mt-1">{t('rev.h.releasedOn', { date: fmt.day(h.releasedAt) })}</div>}
                          </td>
                          <td className="text-end">
                            {q.data.canManage && h.active && (
                              <IconButton label={t('rev.h.releaseFor', { name: L(h.nameEn, h.nameAr) })} onClick={() => setReleasing(h)} data-testid="hold-release"><LockKeyholeOpen /></IconButton>
                            )}
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
      </Card>
      {search.modal === 'place' && q.data?.canManage && <PlaceModal onClose={() => setModal()} />}
      {releasing && <ReleaseModal hold={releasing} onClose={() => setReleasing(null)} />}
    </div>
  );
}

function useErrors() {
  const { t } = useTranslation();
  return (e: ApiError) => Object.fromEntries(Object.entries(e.fieldErrors).map(([k, v]) => [k, t(`rev.err.${v[0]}`, { defaultValue: v[0] })]));
}

function PlaceModal({ onClose }: { onClose: () => void }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const toErrors = useErrors();
  const types = useApiQuery<DocumentTypeDto[]>(['adm', 'doc-types'], '/adm/document-types');
  const units = useApiQuery<OrgUnitDto[]>(['adm', 'org-units', false], '/adm/org-units');
  const [f, setF] = useState({ nameEn: '', nameAr: '', matterRef: '', scopeType: 'document' as HoldScope, scopeRef: '', reason: '' });
  const [errs, setErrs] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const set = (patch: Partial<typeof f>) => setF((x) => ({ ...x, ...patch }));
  const save = async () => {
    setBusy(true); setErrs({});
    try {
      await api.post('/reviews/legal-holds', { ...f, nameAr: f.nameAr || null, matterRef: f.matterRef || null, scopeRef: f.scopeType === 'tenant' ? null : f.scopeRef });
      await qc.invalidateQueries({ queryKey: HOLDS_KEY });
      toast.success(t('rev.h.placed'));
      onClose();
    } catch (e) {
      if (e instanceof ApiError && e.status === 400) setErrs(toErrors(e)); else onError(e);
    } finally { setBusy(false); }
  };
  const refField = f.scopeType === 'document_type'
    ? <Select id="hold-ref" value={f.scopeRef} onChange={(e) => set({ scopeRef: e.target.value })} data-testid="hold-ref"
      options={[{ value: '', label: t('rev.h.pick') }, ...(types.data ?? []).filter((x) => x.active).map((x) => ({ value: x.code, label: `${x.code} — ${L(x.nameEn, x.nameAr)}` }))]} />
    : f.scopeType === 'org_unit'
      ? <Select id="hold-ref" value={f.scopeRef} onChange={(e) => set({ scopeRef: e.target.value })} data-testid="hold-ref"
        options={[{ value: '', label: t('rev.h.pick') }, ...(units.data ?? []).map((x) => ({ value: x.code, label: `${x.code} — ${L(x.nameEn, x.nameAr)}` }))]} />
      : <Input id="hold-ref" dir="ltr" value={f.scopeRef} placeholder="POL-LG-0009" onChange={(e) => set({ scopeRef: e.target.value })} data-testid="hold-ref" />;
  return (
    <Modal open size="lg" onOpenChange={(o) => !o && onClose()} title={t('rev.h.place')} description={t('rev.h.placeD')} closeLabel={t('common.cancel')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button>
        <Button variant="primary" loading={busy} disabled={!f.nameEn.trim() || f.reason.trim().length < REASON_MIN || (f.scopeType !== 'tenant' && !f.scopeRef.trim())} onClick={() => void save()} data-testid="hold-save">{t('rev.h.place')}</Button></>}>
      <div className="flex flex-col gap-4" data-testid="hold-modal">
        <div className="grid sm:grid-cols-2 gap-4">
          <Field label={t('rev.h.nameEn')} required error={errs.nameEn}>{(id) => <Input id={id} dir="ltr" value={f.nameEn} onChange={(e) => set({ nameEn: e.target.value })} data-testid="hold-name" />}</Field>
          <Field label={t('rev.h.nameAr')} optionalLabel={t('common.optional')}>{(id) => <Input id={id} dir="rtl" lang="ar" value={f.nameAr} onChange={(e) => set({ nameAr: e.target.value })} />}</Field>
        </div>
        <Field label={t('rev.h.ref')} optionalLabel={t('common.optional')} help={t('rev.h.refHelp')}>{(id, d) => <Input id={id} aria-describedby={d} dir="ltr" value={f.matterRef} onChange={(e) => set({ matterRef: e.target.value })} />}</Field>
        <div className="grid sm:grid-cols-2 gap-4">
          <Field label={t('rev.h.col.scope')} required error={errs.scopeType}>
            {(id) => <Select id={id} value={f.scopeType} onChange={(e) => set({ scopeType: e.target.value as HoldScope, scopeRef: '' })} data-testid="hold-scope"
              options={(['document', 'document_type', 'org_unit', 'tenant'] as const).map((s) => ({ value: s, label: t(`rev.h.scope.${s}`) }))} />}
          </Field>
          {f.scopeType !== 'tenant' && (
            <div className="field">
              <label className="label" htmlFor="hold-ref">{t(`rev.h.refOf.${f.scopeType}`)}<span className="req" aria-hidden>*</span></label>
              {refField}
              {errs.scopeRef && <span className="err" role="alert">{errs.scopeRef}</span>}
            </div>
          )}
        </div>
        <Field label={t('rev.h.reason')} required error={errs.reason} help={t('rev.h.reasonHelp', { n: REASON_MIN })}>
          {(id, d) => <Textarea id={id} aria-describedby={d} rows={3} value={f.reason} onChange={(e) => set({ reason: e.target.value })} data-testid="hold-reason" />}
        </Field>
        <div className="rounded-xl p-3 bg-[var(--warning-soft)] text-[var(--warning-ink)] text-[13px] flex gap-2"><TriangleAlert className="ic shrink-0 mt-0.5" aria-hidden /><span>{t('rev.h.placeWarn')}</span></div>
      </div>
    </Modal>
  );
}

function ReleaseModal({ hold, onClose }: { hold: LegalHold; onClose: () => void }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const num = useNum();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const toErrors = useErrors();
  const [reason, setReason] = useState('');
  const [tried, setTried] = useState(false);
  const [errs, setErrs] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const short = reason.trim().length < REASON_MIN;
  const save = async () => {
    setTried(true);
    if (short) return;
    setBusy(true); setErrs({});
    try {
      await api.post(`/reviews/legal-holds/${hold.id}/release`, { reason: reason.trim() });
      await qc.invalidateQueries({ queryKey: HOLDS_KEY });
      toast.success(t('rev.h.releasedT'));
      onClose();
    } catch (e) {
      if (e instanceof ApiError && e.status === 400) setErrs(toErrors(e)); else onError(e);
    } finally { setBusy(false); }
  };
  return (
    <Modal open onOpenChange={(o) => !o && onClose()} title={t('rev.h.release')} description={`${L(hold.nameEn, hold.nameAr)}${hold.matterRef ? ` · ${hold.matterRef}` : ''}`} closeLabel={t('common.cancel')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button><Button variant="danger" loading={busy} onClick={() => void save()} data-testid="hold-release-confirm">{t('rev.h.release')}</Button></>}>
      <div className="flex flex-col gap-4" data-testid="hold-release-modal">
        <p className="text-[13.5px]">{t('rev.h.releaseD', { count: hold.itemsHeld, n: num(hold.itemsHeld) })}</p>
        <Field label={t('rev.h.reason')} required error={errs.reason ?? (tried && short ? t('rev.h.relErr', { n: REASON_MIN }) : undefined)}>
          {(id, d) => <Textarea id={id} aria-describedby={d} rows={3} value={reason} placeholder={t('rev.h.relPh')} onChange={(e) => setReason(e.target.value)} data-testid="hold-release-reason" />}
        </Field>
      </div>
    </Modal>
  );
}
