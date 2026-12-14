import { useState } from 'react';
import { Link, useNavigate, useParams } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { ArrowLeftRight, Download, FilePlus2, Files, PackageCheck, Plus, ShieldCheck, Trash2 } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { AiLabel, Button, Card, CardHeader, IconButton, ProgressBar, ScreenState, StatusChip, TableSkeleton, toast, type LifecycleStatus } from '@epms/ui';
import { download } from '../../adm/lib';
import { useFmt } from '../../adm/components';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import { CMP_KEY, CoverageChip, FwDot } from '../lib';
import { AddMappingModal } from '../MappingPanel';
import type { ControlPage as ControlPageDto } from '../types';

/** Control detail (M15 §7.2, CMP-05/09): texts in both languages, mapped documents with approval/review/attestation, equivalents and the evidence pack. */
export function ControlPage() {
  const { t } = useTranslation();
  const bi = useBilingual();
  const fmt = useFmt();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const { code } = useParams({ strict: false }) as { code: string };
  const page = useApiQuery<ControlPageDto>([...CMP_KEY, 'control', code], `/controls/${encodeURIComponent(code)}`);
  const [busy, setBusy] = useState<string | null>(null);
  const [mapping, setMapping] = useState(false);

  if (page.isPending) return <div className="page max-w-[1300px]"><TableSkeleton rows={6} cols={5} /></div>;
  if (page.error) return <div className="page"><ScreenState kind={page.error.status === 403 ? 'forbidden' : page.error.status === 404 ? 'notFound' : 'error'} traceId={page.error.traceId} onRetry={() => void page.refetch()} /></div>;
  const p = page.data;
  const c = p.control;
  const stamp = new Date().toISOString().slice(0, 10).replaceAll('-', '');
  const pack = (format: 'pdf' | 'csv') => {
    setBusy(format);
    download(`/controls/${encodeURIComponent(c.code)}/evidence.${format}`, `control-evidence-${c.code}-${stamp}.${format}`).catch(onError).finally(() => setBusy(null));
  };
  const unmap = async (mappingId: string, doc: string) => {
    try { await api.delete(`/mappings/${mappingId}`); toast.success(t('cmp.map.removed', { code: c.code, doc })); await qc.invalidateQueries({ queryKey: CMP_KEY }); } catch (e) { onError(e); }
  };

  return (
    <div className="page max-w-[1300px]" data-testid="cmp-control" data-code={c.code}>
      <section className="card p-5 flex flex-col md:flex-row gap-4 md:items-center">
        <span className="tile lg t-teal"><ShieldCheck className="ic" aria-hidden /></span>
        <div className="flex-1 min-w-0">
          <div className="flex items-center gap-2 flex-wrap">
            <span className="id c-brand font-bold">{c.code}</span>
            <Link to="/frameworks/$id" params={{ id: c.frameworkId }} className="tag hover:underline"><FwDot color={p.frameworkColor} /> {c.frameworkShort} · {bi(p.domainNameEn, p.domainNameAr)}</Link>
            <CoverageChip level={c.coverage} via={c.viaEquivalence} pending={p.pending} />
            {c.status !== 'active' && <span className="tag">{t('cmp.ctl.removed')}</span>}
          </div>
          <h2 className="text-[21px] font-bold mt-1">{bi(c.titleEn, c.titleAr)}</h2>
        </div>
        {p.canExport && (
          <div className="flex flex-wrap gap-2">
            <Button variant="primary" icon={<PackageCheck />} loading={busy === 'pdf'} onClick={() => pack('pdf')} data-testid="cmp-pack-pdf">{t('cmp.ctl.pack')}</Button>
            <Button variant="secondary" icon={<Download />} loading={busy === 'csv'} onClick={() => pack('csv')} data-testid="cmp-pack-csv">{t('cmp.ctl.packCsv')}</Button>
          </div>
        )}
      </section>

      <div className="grid md:grid-cols-2 gap-4 mt-4">
        <section className="card card-b" lang="en" dir="ltr"><div className="text-[12px] font-bold muted mb-1">EN</div>
          <p className="text-[13.5px] leading-relaxed font-semibold">{c.titleEn ?? '—'}</p>{c.textEn && <p className="text-[13.5px] leading-relaxed mt-1 whitespace-pre-line">{c.textEn}</p>}</section>
        <section className="card card-b" lang="ar" dir="rtl"><div className="text-[12px] font-bold muted mb-1">AR</div>
          <p className="text-[13.5px] leading-relaxed font-semibold">{c.titleAr ?? '—'}</p>{c.textAr && <p className="text-[13.5px] leading-relaxed mt-1 whitespace-pre-line">{c.textAr}</p>}</section>
      </div>

      <Card className="mt-4" data-testid="cmp-control-docs">
        <CardHeader icon={<Files />} title={t('cmp.mappedDocs')} subtitle={t('cmp.ctl.docsD')} count={p.documents.length}
          actions={p.canMap && p.documents.length > 0 && c.status === 'active' ? <Button variant="secondary" size="sm" icon={<Plus />} onClick={() => setMapping(true)} data-testid="cmp-ctl-map">{t('cmp.map.add')}</Button> : undefined} />
        {p.documents.length === 0 ? <ScreenState kind="empty" title={t('cmp.ctl.noneT')} description={t('cmp.ctl.noneD')} action={p.canMap && c.status === 'active' ? (
          <div className="flex flex-wrap justify-center gap-2">
            <Button variant="primary" icon={<Plus />} onClick={() => setMapping(true)} data-testid="cmp-ctl-map">{t('cmp.map.add')}</Button>
            <Link to="/documents/new" className="btn btn-secondary"><FilePlus2 className="ic" aria-hidden />{t('cmp.ctl.newDoc')}</Link>
          </div>) : undefined} /> : (
          <div className="tbl-wrap"><table className="tbl">
            <thead><tr><th>{t('cmp.ctl.document')}</th><th>{t('cmp.ctl.status')}</th><th className="hidden md:table-cell">{t('cmp.ctl.approvedOn')}</th><th className="hidden md:table-cell">{t('cmp.ctl.nextReview')}</th><th style={{ minWidth: 150 }}>{t('cmp.ctl.attestation')}</th><th>{t('cmp.coverage')}</th>{p.canMap && <th><span className="sr-only">{t('common.actions')}</span></th>}</tr></thead>
            <tbody>{p.documents.map((d) => (
              <tr key={d.mappingId} className="cursor-pointer" data-testid="cmp-control-doc" data-doc={d.code} onClick={() => void navigate({ to: '/documents/$code', params: { code: d.code } })}>
                <td><div className="strong">{bi(d.titleEn, d.titleAr)}</div><div className="id">{d.code}{d.version && <> · {d.version}</>}{d.clauseNumber && <> · {t('cmp.clauseNo', { n: d.clauseNumber })}</>}</div>
                  {d.aiSuggested && <div className="mt-1"><AiLabel>{t('cmp.map.ai')}</AiLabel></div>}</td>
                <td><StatusChip status={d.status as LifecycleStatus} /></td>
                <td className="hidden md:table-cell">{d.approvedOn ? fmt.day(d.approvedOn) : '—'}</td>
                <td className="hidden md:table-cell">{d.nextReview ? fmt.day(d.nextReview) : '—'}</td>
                <td>{d.attestationPct == null ? <span className="muted">—</span> : (
                  <div className="flex items-center gap-2"><div className="flex-1"><ProgressBar value={d.attestationPct} tone={d.attestationPct >= 80 ? 'success' : d.attestationPct >= 50 ? 'warning' : 'danger'} label={t('cmp.ctl.attOf', { pct: d.attestationPct })} /></div><span className="text-[12px] num">{d.attestationPct}%</span></div>
                )}</td>
                <td><CoverageChip level={d.coverage} /></td>
                {p.canMap && <td><div className="actions">{d.canEdit && <IconButton label={t('cmp.map.removeOf', { code: c.code, doc: d.code })} tone="danger" onClick={(e) => { e.stopPropagation(); void unmap(d.mappingId, d.code); }} data-testid="cmp-unmap"><Trash2 className="ic" aria-hidden /></IconButton>}</div></td>}
              </tr>
            ))}</tbody>
          </table></div>
        )}
      </Card>

      <AddMappingModal open={mapping} onOpenChange={setMapping} control={c} />
      {p.equivalents.length > 0 && (
        <Card className="mt-4" data-testid="cmp-control-eq">
          <CardHeader icon={<ArrowLeftRight />} title={t('cmp.ctl.equivalents')} subtitle={t('cmp.ctl.equivalentsD')} count={p.equivalents.length} />
          <ul className="px-5 pb-4 flex flex-wrap gap-2">{p.equivalents.map((e) => (
            <li key={e.controlId}><Link to="/controls/$code" params={{ code: e.code }} className="tag hover:underline"><span className="id">{e.code}</span> · {e.frameworkShort} · {bi(e.titleEn, e.titleAr)}</Link></li>
          ))}</ul>
        </Card>
      )}
    </div>
  );
}
