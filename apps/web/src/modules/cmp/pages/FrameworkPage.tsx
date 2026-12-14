import { useState } from 'react';
import { Link, useNavigate, useParams, useSearch } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { GitCompare, PackageCheck, Plus, Search, Trash2, Upload } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Button, Chart, Chip, Field, IconButton, Input, Modal, Ring, ScreenState, Select, TableSkeleton, Tabs, Textarea, baseOption, toast } from '@epms/ui';
import { useFmt } from '../../adm/components';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import { useNum } from '../../pub/lib';
import { CMP_KEY, CoverageChip, FwBar, hexA, pctOf } from '../lib';
import type { ChangeLog, ControlRow, FrameworkDetail, FrameworkInfo } from '../types';

type Tab = 'controls' | 'domains' | 'changes';

/** Framework detail (M15 §7.1, CMP-01/04/05): header with % ready, coverage chips and the domain radar; Controls, Domains and the version change log. */
export function FrameworkPage() {
  const { t } = useTranslation();
  const bi = useBilingual();
  const { id } = useParams({ strict: false }) as { id: string };
  const search = useSearch({ strict: false }) as { tab?: string; domain?: string };
  const navigate = useNavigate();
  const detail = useApiQuery<FrameworkDetail>([...CMP_KEY, 'framework', id], `/frameworks/${id}`);
  const tab: Tab = search.tab === 'domains' || search.tab === 'changes' ? search.tab : 'controls';
  const setTab = (v: Tab) => void navigate({ to: '/frameworks/$id', params: { id }, search: { tab: v === 'controls' ? undefined : v }, replace: true });

  if (detail.isPending) return <div className="page"><TableSkeleton rows={6} cols={5} /></div>;
  if (detail.error) return <div className="page"><ScreenState kind={detail.error.status === 403 ? 'forbidden' : detail.error.status === 404 ? 'notFound' : 'error'} traceId={detail.error.traceId} onRetry={() => void detail.refetch()} /></div>;
  const { framework: f, canManage, predecessorVersion } = detail.data;
  const name = bi(f.nameEn, f.nameAr);
  const tabs = [{ id: 'controls', label: t('cmp.t.controls') }, { id: 'domains', label: t('cmp.t.domains') },
    ...(predecessorVersion ? [{ id: 'changes', label: t('cmp.t.changes') }] : [])];

  return (
    <div className="page" data-testid="cmp-framework" data-short={f.short}>
      <section className="card overflow-hidden">
        <div className="h-1.5" style={{ background: f.color }} />
        <div className="p-5 flex flex-col lg:flex-row gap-5 lg:items-center">
          <Ring value={f.pct} size={110} stroke={11} color={f.color} label={t('cmp.fw.readyOf', { name, pct: f.pct })}>
            <span className="flex flex-col items-center leading-tight"><span className="text-[22px] font-bold num" data-testid="cmp-fw-pct">{f.pct}%</span><span className="text-[11px] muted">{t('cmp.ready')}</span></span>
          </Ring>
          <div className="flex-1 min-w-0">
            <h2 className="text-[22px] font-bold">{name}</h2>
            <div className="muted text-[13px]">{bi(f.authorityEn, f.authorityAr)} · <span className="num">{t('cmp.vLabel', { v: f.version })}</span> · {t('cmp.nControls', { count: f.controls })}{!f.active && <> · {t('cmp.fw.inactive')}</>}</div>
            <div className="flex flex-wrap gap-2 mt-3" data-testid="cmp-fw-chips">
              <Chip tone="green">{t('cmp.cov.full')}: <span className="num">{f.full}</span></Chip>
              <Chip tone="amber">{t('cmp.cov.partial')}: <span className="num">{f.partial}</span></Chip>
              <Chip tone="red">{t('cmp.cov.none')}: <span className="num">{f.controls - f.mapped}</span></Chip>
            </div>
            {canManage && (
              <div className="flex flex-wrap gap-2 mt-3">
                <Link to="/frameworks/import" search={{ target: f.id, mode: 'version' }} className="btn btn-secondary btn-sm" data-testid="cmp-new-version"><Upload className="ic" aria-hidden />{t('cmp.fw.newVersion')}</Link>
                <Link to="/frameworks/import" search={{ target: f.id, mode: 'update' }} className="btn btn-ghost btn-sm" data-testid="cmp-import-into">{t('cmp.fw.importInto')}</Link>
              </div>
            )}
          </div>
          {f.domains.length >= 3 && <div className="w-full lg:w-[300px]"><DomainRadar f={f} /></div>}
        </div>
        <div className="px-4"><Tabs items={tabs} value={tab} onChange={(v) => setTab(v as Tab)} label={t('cmp.t.label')} /></div>
      </section>
      {tab === 'controls' && <ControlsTab key={search.domain ?? ''} f={f} canManage={canManage} initialDomain={search.domain} />}
      {tab === 'domains' && <DomainsTab f={f} />}
      {tab === 'changes' && <ChangesTab id={f.id} />}
    </div>
  );
}

function DomainRadar({ f }: { f: FrameworkInfo }) {
  const { t } = useTranslation();
  const bi = useBilingual();
  return (
    <Chart height={190} label={t('cmp.radar')} option={(th) => ({
      ...baseOption(th),
      tooltip: { ...((baseOption(th) as { tooltip?: object }).tooltip ?? {}), trigger: 'item' },
      legend: { show: false },
      radar: {
        indicator: f.domains.map((d) => ({ name: bi(d.nameEn, d.nameAr), max: 100 })), radius: '62%',
        axisName: { color: th.muted, fontSize: 10.5, fontFamily: th.font }, splitLine: { lineStyle: { color: th.grid } }, splitArea: { show: false }, axisLine: { lineStyle: { color: th.grid } },
      },
      series: [{ type: 'radar', symbolSize: 4, data: [{ value: f.domains.map((d) => pctOf(d.mapped, d.controls)), name: f.short,
        lineStyle: { color: f.color, width: 2 }, itemStyle: { color: f.color }, areaStyle: { color: hexA(f.color, 0.2) } }] }],
    })} />
  );
}

function ControlsTab({ f, canManage, initialDomain }: { f: FrameworkInfo; canManage: boolean; initialDomain?: string }) {
  const { t } = useTranslation();
  const bi = useBilingual();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [q, setQ] = useState('');
  const [domain, setDomain] = useState(initialDomain && f.domains.some((d) => d.id === initialDomain) ? initialDomain : '');
  const [coverage, setCoverage] = useState('');
  const [adding, setAdding] = useState(false);
  const params = new URLSearchParams();
  if (q.trim()) params.set('q', q.trim());
  if (domain) params.set('domain', domain);
  if (coverage) params.set('coverage', coverage);
  const rows = useApiQuery<{ items: ControlRow[] }>([...CMP_KEY, 'controls', f.id, params.toString()], `/frameworks/${f.id}/controls?${params}`);
  const domainName = (id: string) => { const d = f.domains.find((x) => x.id === id); return d ? bi(d.nameEn, d.nameAr) : ''; };
  const remove = async (c: ControlRow) => {
    try {
      const r = await api.delete<{ outcome: string }>(`/frameworks/${f.id}/controls/${c.id}`);
      toast.success(t(r.outcome === 'deleted' ? 'cmp.ctl.deleted' : 'cmp.ctl.retired', { code: c.code }));
      await qc.invalidateQueries({ queryKey: CMP_KEY });
    } catch (e) { onError(e); }
  };
  return (
    <section className="card mt-4" data-testid="cmp-controls">
      <div className="flex flex-wrap items-center gap-2 px-5 py-3">
        <div className="relative flex-1 min-w-[200px]">
          <Search className="ic absolute top-1/2 -translate-y-1/2 start-3 muted" aria-hidden />
          <Input className="ps-9" inputSize="sm" value={q} onChange={(e) => setQ(e.target.value)} placeholder={t('cmp.ctl.search')} aria-label={t('cmp.ctl.search')} data-testid="cmp-ctl-search" />
        </div>
        <Select className="input-sm w-auto" aria-label={t('cmp.domain')} value={domain} onChange={(e) => setDomain(e.target.value)} data-testid="cmp-ctl-domain"
          options={[{ value: '', label: t('cmp.anyDomain') }, ...f.domains.map((d) => ({ value: d.id, label: bi(d.nameEn, d.nameAr) }))]} />
        <Select className="input-sm w-auto" aria-label={t('cmp.coverage')} value={coverage} onChange={(e) => setCoverage(e.target.value)} data-testid="cmp-ctl-coverage"
          options={[{ value: '', label: t('cmp.anyCoverage') }, ...(['full', 'partial', 'none'] as const).map((c) => ({ value: c, label: t(`cmp.cov.${c}`) }))]} />
        {canManage && <Button variant="secondary" size="sm" icon={<Plus />} onClick={() => setAdding(true)} data-testid="cmp-add-control">{t('cmp.ctl.add')}</Button>}
      </div>
      {rows.isPending ? <TableSkeleton rows={8} cols={5} />
        : rows.error ? <ScreenState kind="error" traceId={rows.error.traceId} onRetry={() => void rows.refetch()} />
        : rows.data.items.length === 0 ? <ScreenState kind="empty" title={t('cmp.ctl.empty')} description={t('cmp.ctl.emptyD')} />
        : (
          <div className="tbl-wrap"><table className="tbl">
            <thead><tr><th>{t('cmp.code')}</th><th>{t('cmp.control')}</th><th className="hidden md:table-cell">{t('cmp.domain')}</th><th>{t('cmp.mappedDocs')}</th><th>{t('cmp.coverage')}</th><th><span className="sr-only">{t('common.actions')}</span></th></tr></thead>
            <tbody>
              {rows.data.items.map((c) => (
                <tr key={c.id} className="cursor-pointer" data-testid="cmp-ctl-row" data-code={c.code} onClick={() => void navigate({ to: '/controls/$code', params: { code: c.code } })}>
                  <td><Link to="/controls/$code" params={{ code: c.code }} className="id" onClick={(e) => e.stopPropagation()}>{c.code}</Link></td>
                  <td className="strong max-w-[340px] truncate" title={bi(c.titleEn, c.titleAr)}>{bi(c.titleEn, c.titleAr)}{c.status !== 'active' && <span className="tag ms-2">{t('cmp.ctl.removed')}</span>}{!c.titleAr && <Chip tone="amber" className="ms-2" data-testid="cmp-no-arabic">{t('cmp.noArabic')}</Chip>}</td>
                  <td className="hidden md:table-cell"><span className="tag">{domainName(c.domainId)}</span></td>
                  <td><div className="flex flex-wrap gap-1">{c.documents.slice(0, 2).map((d) => <span key={d} className="tag" dir="ltr">{d}</span>)}
                    {c.documents.length > 2 && <span className="tag num">+{c.documents.length - 2}</span>}{c.documents.length === 0 && <span className="muted">—</span>}</div></td>
                  <td><CoverageChip level={c.coverage} via={c.viaEquivalence} pending={c.pending} /></td>
                  <td><div className="actions">
                    <Link to="/controls/$code" params={{ code: c.code }} className="icon-btn" title={t('cmp.evidence')} aria-label={t('cmp.evidenceOf', { code: c.code })} onClick={(e) => e.stopPropagation()}><PackageCheck className="ic" aria-hidden /></Link>
                    {canManage && c.status === 'active' && <IconButton label={t('cmp.ctl.deleteOf', { code: c.code })} tone="danger" onClick={(e) => { e.stopPropagation(); void remove(c); }} data-testid="cmp-ctl-delete"><Trash2 className="ic" aria-hidden /></IconButton>}
                  </div></td>
                </tr>
              ))}
            </tbody>
          </table></div>
        )}
      <AddControlModal f={f} open={adding} onOpenChange={setAdding} />
    </section>
  );
}

function AddControlModal({ f, open, onOpenChange }: { f: FrameworkInfo; open: boolean; onOpenChange: (o: boolean) => void }) {
  const { t } = useTranslation();
  const bi = useBilingual();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [v, setV] = useState({ code: '', domainId: f.domains[0]?.id ?? '', newDomain: '', titleEn: '', titleAr: '', textEn: '', textAr: '' });
  const [tried, setTried] = useState(false);
  const [busy, setBusy] = useState(false);
  const set = (k: keyof typeof v) => (e: { target: { value: string } }) => setV((s) => ({ ...s, [k]: e.target.value }));
  const needDomain = !v.domainId && !v.newDomain.trim();
  const save = async () => {
    setTried(true);
    if (!v.code.trim() || needDomain || (!v.titleEn.trim() && !v.titleAr.trim())) return;
    setBusy(true);
    try {
      let domainId = v.domainId;
      if (!domainId) domainId = (await api.post<{ id: string }>(`/frameworks/${f.id}/domains`, { nameEn: v.newDomain.trim(), nameAr: null })).id;
      await api.post(`/frameworks/${f.id}/controls`, { code: v.code.trim(), domainId, titleEn: v.titleEn.trim() || null, titleAr: v.titleAr.trim() || null, textEn: v.textEn.trim() || null, textAr: v.textAr.trim() || null });
      toast.success(t('cmp.ctl.added', { code: v.code.trim() }));
      await qc.invalidateQueries({ queryKey: CMP_KEY });
      setV((s) => ({ ...s, code: '', titleEn: '', titleAr: '', textEn: '', textAr: '', newDomain: '' }));
      setTried(false);
      onOpenChange(false);
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  return (
    <Modal open={open} onOpenChange={onOpenChange} size="lg" title={t('cmp.ctl.add')} description={t('cmp.ctl.addD')} closeLabel={t('common.cancel')}
      footer={<><Button variant="ghost" onClick={() => onOpenChange(false)}>{t('common.cancel')}</Button><Button variant="primary" loading={busy} onClick={() => void save()} data-testid="cmp-ctl-save">{t('common.save')}</Button></>}>
      <div className="grid sm:grid-cols-2 gap-4">
        <Field label={t('cmp.code')} required error={tried && !v.code.trim() ? t('cmp.err.required') : undefined}>
          {(id, d) => <Input id={id} aria-describedby={d} dir="ltr" value={v.code} onChange={set('code')} placeholder="CSC-6-1" data-testid="cmp-ctl-code" />}
        </Field>
        <Field label={t('cmp.domain')} required error={tried && needDomain ? t('cmp.err.required') : undefined}>
          {(id) => <Select id={id} value={v.domainId} onChange={set('domainId')} options={[...f.domains.map((d) => ({ value: d.id, label: bi(d.nameEn, d.nameAr) })), { value: '', label: t('cmp.ctl.newDomain') }]} />}
        </Field>
        {!v.domainId && <Field label={t('cmp.ctl.newDomainName')} required>{(id) => <Input id={id} value={v.newDomain} onChange={set('newDomain')} />}</Field>}
        <Field label={t('cmp.f.titleEn')} required error={tried && !v.titleEn.trim() && !v.titleAr.trim() ? t('cmp.err.title') : undefined}>
          {(id, d) => <Input id={id} aria-describedby={d} dir="ltr" value={v.titleEn} onChange={set('titleEn')} data-testid="cmp-ctl-title" />}
        </Field>
        <Field label={t('cmp.f.titleAr')}>{(id) => <Input id={id} dir="rtl" value={v.titleAr} onChange={set('titleAr')} />}</Field>
        <Field label={t('cmp.f.textEn')}>{(id) => <Textarea id={id} dir="ltr" rows={3} value={v.textEn} onChange={set('textEn')} />}</Field>
        <Field label={t('cmp.f.textAr')}>{(id) => <Textarea id={id} dir="rtl" rows={3} value={v.textAr} onChange={set('textAr')} />}</Field>
      </div>
    </Modal>
  );
}

function DomainsTab({ f }: { f: FrameworkInfo }) {
  const { t } = useTranslation();
  const bi = useBilingual();
  return (
    <section className="card mt-4 card-b grid md:grid-cols-2 xl:grid-cols-3 gap-3" data-testid="cmp-domains">
      {f.domains.map((d) => {
        const p = pctOf(d.mapped, d.controls);
        const n = bi(d.nameEn, d.nameAr);
        return (
          <div key={d.id} className="p-4 rounded-2xl border border-[var(--border)]" data-testid="cmp-domain">
            <div className="flex items-center justify-between gap-2"><div className="font-bold">{n}</div><span className="tag num">{d.mapped} / {d.controls}</span></div>
            <div className="mt-3"><FwBar value={p} color={f.color} thick label={t('cmp.domainOf', { name: n, m: d.mapped, c: d.controls })} /></div>
            <div className="text-[12px] muted mt-1.5">{t('cmp.mappedPct', { pct: p })}</div>
          </div>
        );
      })}
    </section>
  );
}

const CHANGE_TONE = { added: 'green', changed: 'amber', removed: 'red' } as const;

function ChangesTab({ id }: { id: string }) {
  const { t } = useTranslation();
  const bi = useBilingual();
  const fmt = useFmt();
  const num = useNum();
  const log = useApiQuery<ChangeLog>([...CMP_KEY, 'changes', id], `/frameworks/${id}/changes`);
  if (log.isPending) return <section className="card mt-4"><TableSkeleton rows={3} cols={4} /></section>;
  if (log.error) return <section className="card mt-4"><ScreenState kind="error" traceId={log.error.traceId} onRetry={() => void log.refetch()} /></section>;
  const l = log.data;
  return (
    <section className="card mt-4" data-testid="cmp-changes">
      <div className="card-h">
        <span className="tile t-violet"><GitCompare className="ic" aria-hidden /></span>
        <div className="flex-1">
          <div className="card-title" dir="auto">{t('cmp.ch.title', { from: l.fromVersion ?? '—', to: l.toVersion })}</div>
          <div className="card-sub">{l.importedAt ? t('cmp.ch.sub', { date: fmt.day(l.importedAt), n: num(l.items.length) }) : t('cmp.ch.subNoDate')}</div>
        </div>
      </div>
      {l.items.length === 0 ? <ScreenState kind="empty" title={t('cmp.ch.empty')} /> : (
        <div className="tbl-wrap"><table className="tbl">
          <thead><tr><th>{t('cmp.ch.change')}</th><th>{t('cmp.code')}</th><th>{t('cmp.control')}</th><th>{t('cmp.ch.impacted')}</th></tr></thead>
          <tbody>
            {l.items.map((c) => (
              <tr key={c.id} data-testid="cmp-change" data-change={c.change}>
                <td><Chip tone={CHANGE_TONE[c.change]}>{t(`cmp.ch.${c.change}`)}</Chip></td>
                <td><span className="id">{c.code}</span></td>
                <td>{bi(c.titleEn, c.titleAr)}</td>
                <td><div className="flex flex-wrap gap-1">{c.impacted.length === 0 ? <span className="muted">—</span> : c.impacted.map((d) => (
                  <Link key={d.id} to="/documents/$code" params={{ code: d.code }} className="tag hover:underline" dir="ltr" title={bi(d.titleEn, d.titleAr)}>{d.code}</Link>
                ))}</div></td>
              </tr>
            ))}
          </tbody>
        </table></div>
      )}
    </section>
  );
}
