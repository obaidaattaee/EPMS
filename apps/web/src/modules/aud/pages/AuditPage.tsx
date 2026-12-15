import { useMemo, useState } from 'react';
import { useNavigate, useSearch } from '@tanstack/react-router';
import { useInfiniteQuery, useQueryClient } from '@tanstack/react-query';
import {
  ChevronRight, Copy, Download, ExternalLink, FileSpreadsheet, FileText, Filter, KeySquare, Link2, Link2Off, Plus, ScrollText, Search, Shield,
} from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { perm } from '@epms/permissions';
import { api, useApiQuery, type ApiError } from '@epms/api-client';
import {
  Avatar, Button, Callout, Card, CardHeader, Chart, Chip, Drawer, DropdownMenu, Field, IconButton, Input, Modal, ScreenState, Select, Skeleton, Switch, TableSkeleton, Tabs,
  Textarea, toast, type ChartTheme,
} from '@epms/ui';
import { Page } from '../../../pages/system';
import { useSession } from '../../../lib/session';
import { useApiErrorToast } from '../../iam/lib';
import { AUD_KEY, actionTone, approx, diffLines, hashKey } from '../lib';
import type { Anchor, AuditDetail, AuditPage as AuditPageDto, AuditStatus, ExportLog, Grant, GrantList, Volume } from '../types';

type Tab = 'events' | 'elevated' | 'anchors';

/** Latin digits in both languages; dates and times in the UI language. */
function useFmt() {
  const { i18n } = useTranslation();
  const loc = i18n.language === 'ar' ? 'ar-u-nu-latn' : 'en';
  const dt = new Intl.DateTimeFormat(loc, { dateStyle: 'medium', timeStyle: 'short' });
  const d = new Intl.DateTimeFormat(loc, { dateStyle: 'medium' });
  const nf = new Intl.NumberFormat(loc);
  return {
    loc,
    dateTime: (s: string) => dt.format(new Date(s)),
    date: (s: string) => d.format(new Date(s.length === 10 ? `${s}T00:00:00` : s)),
    num: (n: number) => nf.format(n),
    rel: (s: string) => {
      const mins = Math.round((Date.now() - new Date(s).getTime()) / 60000);
      const rtf = new Intl.RelativeTimeFormat(loc, { numeric: 'auto' });
      if (Math.abs(mins) < 60) return rtf.format(-mins, 'minute');
      if (Math.abs(mins) < 1440) return rtf.format(-Math.round(mins / 60), 'hour');
      return rtf.format(-Math.round(mins / 1440), 'day');
    },
  };
}

/** Audit log (M18 §7.1, §7.3, §7.4): Events | Elevated access | Anchors. `/elevated-access` opens the second tab. */
export function AuditPage({ initialTab = 'events' }: { initialTab?: Tab }) {
  const { t } = useTranslation();
  const { can } = useSession();
  const search = useSearch({ strict: false }) as { tab?: Tab };
  const navigate = useNavigate();
  const canVerify = can(perm('audit.verify'));
  const tab: Tab = search.tab ?? initialTab;
  const status = useApiQuery<AuditStatus>([...AUD_KEY, 'status'], '/audit/status');
  const tabs = [
    { id: 'events', label: t('aud.tab.events') },
    { id: 'elevated', label: t('aud.tab.elevated') },
    ...(canVerify ? [{ id: 'anchors', label: t('aud.tab.anchors') }] : []),
  ];
  const setTab = (id: string) => void navigate({ to: '/$page', params: { page: 'audit' }, search: { tab: id } as never, replace: true });
  const sub = status.data?.configEventsOnly ? `${t('aud.sub', { years: status.data.retentionYears })} ${t('aud.subAdmin')}` : t('aud.sub', { years: status.data?.retentionYears ?? 7 });
  return (
    <Page title={t('nav.audit')} subtitle={sub}>
      <div className="mb-4"><Tabs items={tabs} value={tab} onChange={setTab} label={t('nav.audit')} /></div>
      {tab === 'events' && <EventsTab status={status} />}
      {tab === 'elevated' && <ElevatedTab />}
      {tab === 'anchors' && canVerify && <AnchorsTab />}
    </Page>
  );
}

export function AuditLogPage() { return <AuditPage />; }
export function ElevatedAccessPage() { return <AuditPage initialTab="elevated" />; }

// ── Events ─────────────────────────────────────────────────────────────────────────────────────────────────────

interface Filters { action: string; actor: string; from: string; to: string; objectType: string; ip: string; q: string; includeAuditReads: boolean; operatorOnly: boolean }
const EMPTY: Filters = { action: '', actor: '', from: '', to: '', objectType: '', ip: '', q: '', includeAuditReads: false, operatorOnly: false };

function toQuery(f: Filters) {
  const p = new URLSearchParams();
  if (f.action) p.set('action', f.action);
  if (f.actor) p.set('actor', f.actor);
  if (f.objectType) p.set('objectType', f.objectType);
  if (f.ip) p.set('ip', f.ip);
  if (f.q) p.set('q', f.q);
  if (f.from) p.set('from', new Date(`${f.from}T00:00:00`).toISOString());
  if (f.to) p.set('to', new Date(`${f.to}T23:59:59`).toISOString());
  if (f.includeAuditReads) p.set('includeAuditReads', 'true');
  if (f.operatorOnly) p.set('operatorOnly', 'true');
  return p;
}

function EventsTab({ status }: { status: ReturnType<typeof useApiQuery<AuditStatus>> }) {
  const { t } = useTranslation();
  const fmt = useFmt();
  const { can } = useSession();
  const onError = useApiErrorToast();
  const qc = useQueryClient();
  const [filters, setFilters] = useState<Filters>(EMPTY);
  const [draft, setDraft] = useState<Filters>(EMPTY);
  const [showFilters, setShowFilters] = useState(false);
  const [open, setOpen] = useState<string | null>(null);
  const [verifying, setVerifying] = useState(false);
  const [exporting, setExporting] = useState(false);
  const query = toQuery(filters).toString();
  const events = useInfiniteQuery({
    queryKey: [...AUD_KEY, 'events', query],
    initialPageParam: null as string | null,
    queryFn: ({ pageParam, signal }) => api.get<AuditPageDto>(`/audit/events?${query}&limit=50${pageParam ? `&cursor=${encodeURIComponent(pageParam)}` : ''}`, signal),
    getNextPageParam: (last) => last.nextCursor,
  });
  const actions = useApiQuery<{ items: string[] }>([...AUD_KEY, 'actions'], '/audit/actions', { staleTime: 60_000 });
  const volume = useApiQuery<Volume>([...AUD_KEY, 'volume'], '/audit/volume?days=30');
  const rows = events.data?.pages.flatMap((p) => p.items) ?? [];
  const total = events.data?.pages[0]?.approxTotal ?? 0;
  const canExport = can(perm('audit.export'));
  const canVerify = can(perm('audit.verify'));

  const verify = async () => {
    setVerifying(true);
    try {
      const s = await api.post<AuditStatus>('/audit/verify', {});
      qc.setQueryData([...AUD_KEY, 'status'], s);
      if (s.ok) toast.success(t('aud.chain.verified')); else toast.error(t('aud.chain.broken', { seq: s.firstBrokenSeq ?? 0 }));
    } catch (e) { onError(e); } finally { setVerifying(false); }
  };

  const exportAs = async (format: 'csv' | 'pdf') => {
    setExporting(true);
    try {
      const body = Object.fromEntries(toQuery(filters).entries());
      let job = await api.post<ExportLog>('/audit/exports', { format, filters: { ...body, includeAuditReads: filters.includeAuditReads } });
      toast.info(t('aud.export.preparing'));
      for (let i = 0; i < 120 && (job.status === 'queued' || job.status === 'running'); i++) {
        await new Promise((r) => setTimeout(r, i < 5 ? 700 : 2000));
        job = await api.get<ExportLog>(`/audit/exports/${job.id}`);
      }
      if (job.status !== 'done') { toast.error(t('aud.export.failed')); return; }
      for (const f of job.files) if (f.url) window.open(f.url, '_blank', 'noopener');
      toast.success(t('aud.export.ready'));
    } catch (e) { onError(e); } finally { setExporting(false); }
  };

  return (
    <>
      <div className="grid gap-4 lg:grid-cols-[360px_1fr] mb-4">
        <ChainCard status={status} canVerify={canVerify} verifying={verifying} onVerify={() => void verify()} fmt={fmt} />
        <VolumeCard volume={volume.data} siem={status.data?.siemStreaming ?? false} />
      </div>
      <Card>
        <div className="card-h flex-wrap gap-2">
          <div className="relative flex-1 min-w-[12rem]">
            <Search className="ic absolute top-1/2 -translate-y-1/2 start-3 muted" aria-hidden />
            <Input className="ps-9" placeholder={t('aud.search')} aria-label={t('aud.search')} value={draft.q}
              onChange={(e) => setDraft({ ...draft, q: e.target.value })} onKeyDown={(e) => { if (e.key === 'Enter') setFilters({ ...draft }); }} data-testid="aud-search" />
          </div>
          <Button variant="secondary" size="sm" onClick={() => setShowFilters(!showFilters)} aria-expanded={showFilters} data-testid="aud-filter-toggle">
            <Filter className="ic" aria-hidden />{t('aud.filters')}</Button>
          {canExport && (
            <DropdownMenu trigger={<Button size="sm" loading={exporting} data-testid="aud-export"><Download className="ic" aria-hidden />{t('aud.export.label')}</Button>}
              sections={[{ items: [
                { id: 'csv', label: t('aud.export.csv'), icon: <FileSpreadsheet />, onSelect: () => void exportAs('csv') },
                { id: 'pdf', label: t('aud.export.pdf'), icon: <FileText />, onSelect: () => void exportAs('pdf') },
              ] }]} />
          )}
        </div>
        {showFilters && (
          <div className="card-b grid gap-3 sm:grid-cols-2 lg:grid-cols-4 border-b border-[var(--line)]" data-testid="aud-filter-panel">
            <Field label={t('aud.f.action')}>{(id, d) => <>
              <Select id={id} aria-describedby={d} value={draft.action} onChange={(e) => setDraft({ ...draft, action: e.target.value })} data-testid="aud-f-action"
                options={[{ value: '', label: t('aud.f.any') }, ...(actions.data?.items ?? []).map((a) => ({ value: a, label: a }))]} />
            </>}</Field>
            <Field label={t('aud.f.actor')}>{(id, d) => <><Input id={id} aria-describedby={d} value={draft.actor} onChange={(e) => setDraft({ ...draft, actor: e.target.value })} dir="ltr" placeholder={t('aud.f.actorHint')} /></>}</Field>
            <Field label={t('aud.f.from')}>{(id, d) => <><Input id={id} aria-describedby={d} type="date" value={draft.from} onChange={(e) => setDraft({ ...draft, from: e.target.value })} /></>}</Field>
            <Field label={t('aud.f.to')}>{(id, d) => <><Input id={id} aria-describedby={d} type="date" value={draft.to} onChange={(e) => setDraft({ ...draft, to: e.target.value })} /></>}</Field>
            <Field label={t('aud.f.objectType')}>{(id, d) => <><Input id={id} aria-describedby={d} value={draft.objectType} onChange={(e) => setDraft({ ...draft, objectType: e.target.value })} dir="ltr" /></>}</Field>
            <Field label={t('aud.f.ip')}>{(id, d) => <><Input id={id} aria-describedby={d} value={draft.ip} onChange={(e) => setDraft({ ...draft, ip: e.target.value })} dir="ltr" placeholder="10.20.0.0/16" /></>}</Field>
            <div className="flex flex-col gap-2 justify-end">
              <Switch label={t('aud.f.operator')} checked={draft.operatorOnly} onChange={(e) => setDraft({ ...draft, operatorOnly: e.target.checked })} />
              <Switch label={t('aud.f.reads')} checked={draft.includeAuditReads} onChange={(e) => setDraft({ ...draft, includeAuditReads: e.target.checked })} />
            </div>
            <div className="flex gap-2 items-end">
              <Button size="sm" onClick={() => setFilters({ ...draft })} data-testid="aud-apply">{t('aud.f.apply')}</Button>
              <Button size="sm" variant="ghost" onClick={() => { setDraft(EMPTY); setFilters(EMPTY); }}>{t('aud.f.clear')}</Button>
            </div>
          </div>
        )}
        <EventsTable state={events} rows={rows} onOpen={setOpen} fmt={fmt} />
        <div className="card-b flex items-center justify-between gap-3 text-[12.5px]">
          <span className="muted" data-testid="aud-count">{t('aud.count', { shown: fmt.num(rows.length), total: approx(total, fmt.loc) })}</span>
          {events.hasNextPage && <Button size="sm" variant="secondary" loading={events.isFetchingNextPage} onClick={() => void events.fetchNextPage()} data-testid="aud-more">{t('aud.more')}</Button>}
        </div>
      </Card>
      <EventDrawer id={open} onClose={() => setOpen(null)} fmt={fmt} />
    </>
  );
}

function ChainCard({ status, canVerify, verifying, onVerify, fmt }: { status: ReturnType<typeof useApiQuery<AuditStatus>>; canVerify: boolean; verifying: boolean;
  onVerify: () => void; fmt: ReturnType<typeof useFmt> }) {
  const { t } = useTranslation();
  const s = status.data;
  if (status.isPending) return <Card className="card-b"><Skeleton className="h-28" /></Card>;
  if (status.error || !s) return <Card><ScreenState kind={status.error?.status === 403 ? 'forbidden' : 'error'} onRetry={() => void status.refetch()} /></Card>;
  const ok = s.ok;
  return (
    <Card className={ok ? 'feature' : ''} data-testid="aud-chain" data-ok={ok}
      style={ok ? { borderColor: 'var(--green-soft, #C0F0D5)' } : { background: 'var(--danger-soft, #FFEAE5)', borderColor: 'var(--danger, #DB3030)' }}>
      <div className="card-b flex gap-4 items-start">
        <span className={`tile ${ok ? 't-green' : 't-red'}`} style={{ width: 64, height: 64 }} aria-hidden><span className="ic">{ok ? <Link2 /> : <Link2Off />}</span></span>
        <div className="min-w-0">
          <div className="font-bold text-[16px]">{ok ? t('aud.chain.ok') : t('aud.chain.brokenAt', { seq: s.firstBrokenSeq ?? 0 })}</div>
          {ok ? <p className="muted text-[12.5px] mt-1">{t('aud.chain.meta', { n: fmt.num(s.eventCount), when: s.lastVerifiedAt ? fmt.rel(s.lastVerifiedAt) : t('aud.chain.never') })}</p>
            : <p className="text-[12.5px] mt-1">{t('aud.chain.contact')}</p>}
          {canVerify && <Button variant="ghost" size="sm" className="mt-1" loading={verifying} onClick={onVerify} data-testid="aud-verify">{t('aud.chain.verify')}</Button>}
          {s.lastAnchor && (
            <p className="text-[12px] muted mt-1">{t('aud.chain.anchor')} {fmt.date(s.lastAnchor.date)} · <span className="mono" dir="ltr">{hashKey(s.lastAnchor.hash)}</span></p>
          )}
        </div>
      </div>
    </Card>
  );
}

function VolumeCard({ volume, siem }: { volume?: Volume; siem: boolean }) {
  const { t } = useTranslation();
  const option = useMemo(() => (th: ChartTheme) => ({
    grid: { left: 4, right: 4, top: 8, bottom: 4 }, tooltip: { trigger: 'axis' },
    xAxis: { type: 'category', show: false, inverse: th.rtl, data: volume?.points.map((p) => p.date) ?? [] },
    yAxis: { type: 'value', show: false },
    series: [{ type: 'bar', data: volume?.points.map((p) => p.count) ?? [], itemStyle: { color: '#00684A', opacity: 0.75 }, barWidth: '70%' }],
  }), [volume]);
  return (
    <Card>
      <CardHeader title={t('aud.volume')} icon={<ScrollText />} actions={<Chip tone={siem ? 'green' : 'grey'}>{siem ? t('aud.siem.on') : t('aud.siem.off')}</Chip>} />
      <div className="card-b !pt-0">{volume ? <Chart option={option} height={110} label={t('aud.volume')} /> : <Skeleton className="h-24" />}</div>
    </Card>
  );
}

function EventsTable({ state, rows, onOpen, fmt }: { state: { isPending: boolean; error: Error | null; refetch: () => unknown };
  rows: AuditPageDto['items']; onOpen: (id: string) => void; fmt: ReturnType<typeof useFmt> }) {
  const { t } = useTranslation();
  if (state.isPending) return <div className="card-b"><TableSkeleton rows={8} cols={5} /></div>;
  if (state.error) {
    const e = state.error as Partial<ApiError>;
    return <ScreenState kind={e.status === 403 ? 'forbidden' : 'error'} traceId={e.traceId} onRetry={() => void state.refetch()} />;
  }
  if (rows.length === 0) return <ScreenState kind="empty" title={t('aud.empty')} description={t('aud.emptyD')} />;
  return (
    <div className="tbl-wrap">
      <table className="tbl" data-testid="aud-table">
        <thead><tr>
          <th scope="col">{t('aud.col.time')}</th><th scope="col">{t('aud.col.actor')}</th><th scope="col">{t('aud.col.action')}</th>
          <th scope="col" className="hidden md:table-cell">{t('aud.col.object')}</th><th scope="col" className="hidden lg:table-cell">{t('aud.col.ip')}</th>
          <th scope="col" className="hidden xl:table-cell">{t('aud.col.hash')}</th><th scope="col"><span className="sr-only">{t('aud.open')}</span></th>
        </tr></thead>
        <tbody>
          {rows.map((r) => (
            <tr key={r.id} className="cursor-pointer" onClick={() => onOpen(r.id)} data-testid="aud-row">
              <td className="num whitespace-nowrap">{fmt.dateTime(r.at)}{r.cold && <Chip tone="slate" dot={false} className="ms-2">{t('aud.cold')}</Chip>}</td>
              <td><ActorCell row={r} /></td>
              <td><Chip tone={actionTone(r.action, r.family)} dot={false}><span className="mono" dir="ltr">{r.action}</span></Chip></td>
              <td className="hidden md:table-cell max-w-[16rem] truncate"><bdi dir="ltr">{r.objectLabel ?? r.objectId}</bdi></td>
              <td className="hidden lg:table-cell mono"><bdi dir="ltr">{r.ip ?? '—'}</bdi></td>
              <td className="hidden xl:table-cell mono"><bdi dir="ltr">{hashKey(r.hash)}</bdi></td>
              <td><IconButton label={t('aud.open')} onClick={(e) => { e.stopPropagation(); onOpen(r.id); }}><ChevronRight className="rtl:-scale-x-100" /></IconButton></td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function ActorCell({ row }: { row: { actor: AuditPageDto['items'][number]['actor']; actorType: string } }) {
  const { t } = useTranslation();
  if (row.actorType === 'anonymous') return <span className="muted">{t('aud.anonymous')}</span>;
  if (!row.actor) return <span className="muted">{t('aud.system')}</span>;
  return (
    <span className="inline-flex items-center gap-2 min-w-0">
      <Avatar name={row.actor.name} seed={row.actor.id} size="sm" />
      <span className="truncate">{row.actor.name}</span>
      {row.actorType === 'operator' && <Chip tone="navy" dot={false} data-testid="aud-operator">{t('aud.operator')}</Chip>}
    </span>
  );
}

function CopyHash({ value, label }: { value: string; label: string }) {
  const { t } = useTranslation();
  return (
    <div className="flex items-start gap-2">
      <span className="muted text-[12px] w-12 shrink-0">{label}</span>
      <code className="mono text-[11.5px] break-all flex-1" dir="ltr" style={{ color: label === 'hash' ? 'var(--brand)' : undefined }}>{value}</code>
      <IconButton label={t('aud.copy')} onClick={() => { void navigator.clipboard?.writeText(value); toast.success(t('aud.copied')); }}><Copy /></IconButton>
    </div>
  );
}

function EventDrawer({ id, onClose, fmt }: { id: string | null; onClose: () => void; fmt: ReturnType<typeof useFmt> }) {
  const { t } = useTranslation();
  const q = useApiQuery<AuditDetail>([...AUD_KEY, 'event', id], `/audit/events/${id}`, { enabled: !!id });
  const d = q.data;
  const lines = d ? diffLines(d.before, d.after) : [];
  return (
    <Drawer open={!!id} onOpenChange={(o) => { if (!o) onClose(); }} title={d ? d.action : t('aud.event')} closeLabel={t('aud.close')}
      footer={d?.openLink ? <a className="btn btn-secondary btn-sm" href={d.openLink}><ExternalLink className="ic" aria-hidden />{t('aud.openObject')}</a> : undefined}>
      <div data-testid="aud-drawer">
        {q.isPending && <Skeleton className="h-40" />}
        {q.error && <ScreenState kind={q.error.status === 404 ? 'empty' : 'error'} onRetry={() => void q.refetch()} />}
        {d && <>
          <div className="flex items-center gap-3 mb-4">
            <span className="tile t-navy" aria-hidden><span className="ic"><ScrollText /></span></span>
            <div className="min-w-0"><div className="mono font-semibold" dir="ltr">{d.action}</div><div className="muted text-[12px]">#{d.seq} · {fmt.dateTime(d.at)}</div></div>
          </div>
          <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-2 text-[13px] mb-4">
            <dt className="muted">{t('aud.col.actor')}</dt><dd><ActorCell row={d} /></dd>
            <dt className="muted">{t('aud.col.object')}</dt><dd><bdi dir="ltr">{d.objectType} · {d.objectLabel ?? d.objectId}</bdi></dd>
            <dt className="muted">{t('aud.col.ip')}</dt><dd className="mono"><bdi dir="ltr">{d.ip ?? '—'}</bdi></dd>
            <dt className="muted">{t('aud.device')}</dt><dd>{d.device ?? '—'}</dd>
          </dl>
          <h4 className="font-semibold text-[13px] mb-2">{t('aud.diff')}</h4>
          {lines.length === 0 ? <p className="muted text-[12.5px] mb-4">{t('aud.noDiff')}</p> : (
            <div className="grid grid-cols-2 gap-1 mb-4 text-[11.5px] mono" dir="ltr" data-testid="aud-diff">
              {lines.map((l) => [
                <div key={`${l.key}-b`} className="rounded px-2 py-1 break-all" style={l.changed && l.from !== null ? { background: 'var(--danger-soft, #FFEAE5)' } : undefined}>
                  {l.key && <b>{l.key}: </b>}{l.from ?? '—'}</div>,
                <div key={`${l.key}-a`} className="rounded px-2 py-1 break-all" style={l.changed && l.to !== null ? { background: 'var(--success-soft, #E3FCF7)' } : undefined}>
                  {l.key && <b>{l.key}: </b>}{l.to ?? '—'}</div>,
              ])}
            </div>
          )}
          <div className="rounded-lg border border-[var(--line)] p-3 grid gap-2">
            <div className="flex items-center gap-2 text-[12.5px] font-semibold">
              <Shield className="ic" aria-hidden />{d.hashValid ? t('aud.hashOk') : t('aud.hashBad')}
            </div>
            {d.prevHash && <CopyHash value={d.prevHash} label="prev" />}
            <CopyHash value={d.hash} label="hash" />
            <div className="muted text-[12px]">{t('aud.seq')} <span className="mono">{d.seq}</span>{d.traceId && <> · {t('aud.trace')} <span className="mono" dir="ltr">{d.traceId}</span></>}</div>
          </div>
        </>}
      </div>
    </Drawer>
  );
}

// ── Elevated access ──────────────────────────────────────────────────────────────────────────────────────────────

const STATUS_TONE: Record<Grant['status'], 'amber' | 'green' | 'grey' | 'red' | 'slate' | 'violet'> = {
  pending: 'amber', approved: 'green', active: 'violet', rejected: 'red', expired: 'grey', revoked: 'slate',
};

function ElevatedTab() {
  const { t } = useTranslation();
  const fmt = useFmt();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const list = useApiQuery<GrantList>([...AUD_KEY, 'grants'], '/audit/elevated-access');
  const [requesting, setRequesting] = useState(false);
  const act = async (g: Grant, verb: 'approve' | 'reject' | 'revoke') => {
    try {
      await api.post(`/audit/elevated-access/${g.id}/${verb}`, {});
      toast.success(t(`aud.el.done.${verb}`));
      await qc.invalidateQueries({ queryKey: [...AUD_KEY, 'grants'] });
    } catch (e) { onError(e); }
  };
  const daysLeft = (end: string) => Math.max(0, Math.ceil((new Date(end).getTime() - Date.now()) / 86_400_000));
  return (
    <Card>
      <CardHeader title={t('aud.el.title')} subtitle={t('aud.el.sub', { max: list.data?.maxDays ?? 30 })} icon={<KeySquare />} tone="t-violet"
        actions={list.data?.canRequest && <Button size="sm" onClick={() => setRequesting(true)} data-testid="el-request"><Plus className="ic" aria-hidden />{t('aud.el.request')}</Button>} />
      {list.isPending ? <div className="card-b"><TableSkeleton rows={4} cols={6} /></div>
        : list.error ? <ScreenState kind={list.error.status === 403 ? 'forbidden' : 'error'} onRetry={() => void list.refetch()} />
        : (list.data?.items.length ?? 0) === 0 ? <ScreenState kind="empty" title={t('aud.el.empty')} description={t('aud.el.emptyD')} />
        : (
          <div className="tbl-wrap"><table className="tbl" data-testid="el-table">
            <thead><tr>
              <th scope="col">{t('aud.el.grantee')}</th><th scope="col">{t('aud.el.scope')}</th><th scope="col" className="hidden md:table-cell">{t('aud.el.reason')}</th>
              <th scope="col">{t('aud.el.window')}</th><th scope="col">{t('aud.el.status')}</th><th scope="col" className="hidden lg:table-cell">{t('aud.el.approver')}</th>
              <th scope="col"><span className="sr-only">{t('aud.el.actions')}</span></th>
            </tr></thead>
            <tbody>{list.data!.items.map((g) => (
              <tr key={g.id} data-testid="el-row">
                <td>{g.grantee ? <span className="inline-flex items-center gap-2"><Avatar name={g.grantee.name} seed={g.grantee.id} size="sm" />{g.grantee.name}
                  {g.grantee.external && <Chip tone="outline" dot={false}>{t('aud.el.external')}</Chip>}</span> : '—'}</td>
                <td><span className="flex flex-wrap gap-1">
                  {g.orgUnits.length > 0 && <Chip tone="red" dot={false}>{t(`aud.cls.${g.classification}`)} · <bdi dir="ltr">{g.orgUnits.join(', ')}</bdi></Chip>}
                  {g.documentIds.length > 0 && <Chip tone="grey" dot={false}>{t('aud.el.docs', { n: g.documentIds.length })}</Chip>}
                  {g.frameworks.length > 0 && g.status === 'pending' && <Chip tone="grey" dot={false}>{t('aud.el.fws', { n: g.frameworks.length })}</Chip>}
                </span></td>
                <td className="hidden md:table-cell max-w-[18rem] truncate">{g.reason}</td>
                <td className="whitespace-nowrap text-[12.5px]">
                  {g.startsAt && g.endsAt ? <>{fmt.date(g.startsAt)} → {fmt.date(g.endsAt)}{g.status === 'active' && <div className="muted">{t('aud.el.endsIn', { n: daysLeft(g.endsAt) })}</div>}</>
                    : t('aud.el.days', { n: g.days })}
                </td>
                <td><Chip tone={STATUS_TONE[g.status]}>{t(`aud.el.st.${g.status}`)}</Chip></td>
                <td className="hidden lg:table-cell">{g.approver?.name ?? '—'}</td>
                <td className="whitespace-nowrap">
                  {g.canApprove && <>
                    <Button size="sm" onClick={() => void act(g, 'approve')} data-testid="el-approve">{t('aud.el.approve')}</Button>{' '}
                    <Button size="sm" variant="ghost" onClick={() => void act(g, 'reject')} data-testid="el-reject">{t('aud.el.reject')}</Button>
                  </>}
                  {g.canRevoke && <Button size="sm" variant="ghost" onClick={() => void act(g, 'revoke')} data-testid="el-revoke">{t(g.status === 'pending' ? 'aud.el.withdraw' : 'aud.el.revoke')}</Button>}
                </td>
              </tr>
            ))}</tbody>
          </table></div>
        )}
      {requesting && <RequestModal maxDays={list.data?.maxDays ?? 30} onClose={() => setRequesting(false)}
        onDone={() => { setRequesting(false); void qc.invalidateQueries({ queryKey: [...AUD_KEY, 'grants'] }); }} />}
    </Card>
  );
}

function RequestModal({ maxDays, onClose, onDone }: { maxDays: number; onClose: () => void; onDone: () => void }) {
  const { t } = useTranslation();
  const onError = useApiErrorToast();
  const [grantee, setGrantee] = useState('');
  const [classification, setClassification] = useState('restricted');
  const [units, setUnits] = useState('');
  const [docs, setDocs] = useState('');
  const [days, setDays] = useState(Math.min(14, maxDays));
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const people = useApiQuery<{ id: string; nameEn: string; email: string }[]>(
    [...AUD_KEY, 'people', grantee], `/iam/users/lookup?q=${encodeURIComponent(grantee)}`, { enabled: grantee.length >= 2 && !/^[0-9a-f-]{36}$/i.test(grantee) });
  const options = people.data ?? [];
  const list = (s: string) => s.split(/[;,\s]+/).map((x) => x.trim()).filter(Boolean);
  const submit = async () => {
    const e: Record<string, string> = {};
    if (!reason.trim()) e.reason = t('aud.el.reasonReq');
    if (days < 1 || days > maxDays) e.days = t('aud.el.daysMax', { max: maxDays });
    if (list(units).length + list(docs).length === 0) e.scope = t('aud.el.scopeReq');
    setErrors(e);
    if (Object.keys(e).length) return;
    setBusy(true);
    try {
      const documentIds: string[] = [];
      for (const code of list(docs)) documentIds.push((await api.get<{ id: string }>(`/lib/documents/${encodeURIComponent(code)}`)).id);
      await api.post('/audit/elevated-access', { granteeId: /^[0-9a-f-]{36}$/i.test(grantee) ? grantee : null, classification, orgUnits: list(units), documentIds, days, reason });
      toast.success(t('aud.el.requested'));
      onDone();
    } catch (err) { onError(err); } finally { setBusy(false); }
  };
  return (
    <Modal open onOpenChange={(o) => { if (!o) onClose(); }} title={t('aud.el.request')} description={t('aud.el.requestD')} closeLabel={t('aud.close')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('aud.cancel')}</Button><Button loading={busy} onClick={() => void submit()} data-testid="el-submit">{t('aud.el.submit')}</Button></>}>
      <div className="grid gap-3">
        <Field label={t('aud.el.grantee')} help={t('aud.el.granteeHelp')}>{(id, d) => <>
          <Input id={id} aria-describedby={d} value={grantee} onChange={(e) => setGrantee(e.target.value)} placeholder={t('aud.el.self')} list="el-people" data-testid="el-grantee" />
          <datalist id="el-people">{options.map((p) => <option key={p.id} value={p.id}>{`${p.nameEn} · ${p.email}`}</option>)}</datalist>
        </>}</Field>
        <Field label={t('aud.el.ceiling')}>{(id, d) => <>
          <Select id={id} aria-describedby={d} value={classification} onChange={(e) => setClassification(e.target.value)}
            options={['internal', 'confidential', 'restricted'].map((c) => ({ value: c, label: t(`aud.cls.${c}`) }))} />
        </>}</Field>
        <Field label={t('aud.el.units')} help={t('aud.el.unitsHelp')} error={errors.scope}>{(id, d) => <>
          <Input id={id} aria-describedby={d} value={units} onChange={(e) => setUnits(e.target.value)} dir="ltr" placeholder="FIN; HR" data-testid="el-units" />
        </>}</Field>
        <Field label={t('aud.el.documents')} help={t('aud.el.documentsHelp')}>{(id, d) => <>
          <Input id={id} aria-describedby={d} value={docs} onChange={(e) => setDocs(e.target.value)} dir="ltr" placeholder="POL-FN-0009" />
        </>}</Field>
        <Field label={t('aud.el.duration')} error={errors.days} help={t('aud.el.daysMax', { max: maxDays })}>{(id, d) => <>
          <Input id={id} aria-describedby={d} type="number" min={1} max={maxDays} value={days} onChange={(e) => setDays(Number(e.target.value))} data-testid="el-days" />
        </>}</Field>
        <Field label={t('aud.el.reason')} required error={errors.reason}>{(id, d) => <>
          <Textarea id={id} aria-describedby={d} value={reason} onChange={(e) => setReason(e.target.value)} rows={3} data-testid="el-reason" />
        </>}</Field>
      </div>
    </Modal>
  );
}

/** A shell command, shown verbatim in every language. */
const VERIFY_CMD = 'epms-verify pack.zip --anchor anchor.json';

// ── Anchors ──────────────────────────────────────────────────────────────────────────────────────────────────────

function AnchorsTab() {
  const { t } = useTranslation();
  const fmt = useFmt();
  const onError = useApiErrorToast();
  const list = useApiQuery<{ items: Anchor[] }>([...AUD_KEY, 'anchors'], '/audit/anchors');
  const downloadAnchor = async (a: Anchor) => {
    try {
      const { download } = await import('../../adm/lib');
      await download(`/audit/anchors/${a.date}`, `anchor-${a.date}.json`);
    } catch (e) { onError(e); }
  };
  return (
    <Card>
      <CardHeader title={t('aud.an.title')} subtitle={t('aud.an.sub')} icon={<Link2 />} tone="t-green" />
      <div className="card-b !pt-0"><Callout icon={<Shield />}>{t('aud.an.callout')} <code className="mono" dir="ltr">{VERIFY_CMD}</code></Callout></div>
      {list.isPending ? <div className="card-b"><TableSkeleton rows={6} cols={4} /></div>
        : list.error ? <ScreenState kind={list.error.status === 403 ? 'forbidden' : 'error'} onRetry={() => void list.refetch()} />
        : (list.data?.items.length ?? 0) === 0 ? <ScreenState kind="empty" title={t('aud.an.empty')} description={t('aud.an.emptyD')} />
        : (
          <div className="tbl-wrap"><table className="tbl" data-testid="an-table">
            <thead><tr><th scope="col">{t('aud.an.date')}</th><th scope="col">{t('aud.an.seq')}</th><th scope="col">{t('aud.an.hash')}</th>
              <th scope="col" className="hidden md:table-cell">{t('aud.an.lock')}</th><th scope="col"><span className="sr-only">{t('aud.an.download')}</span></th></tr></thead>
            <tbody>{list.data!.items.map((a) => (
              <tr key={a.date}>
                <td className="num">{fmt.date(a.date)}</td>
                <td className="num mono">#{a.headSeq}</td>
                <td><span className="inline-flex items-center gap-1"><code className="mono" dir="ltr">{hashKey(a.headHash)}</code>
                  <IconButton label={t('aud.copy')} onClick={() => { void navigator.clipboard?.writeText(a.headHash); toast.success(t('aud.copied')); }}><Copy /></IconButton></span></td>
                <td className="hidden md:table-cell num">{fmt.date(a.objectLockUntil)}</td>
                <td><Button size="sm" variant="secondary" onClick={() => void downloadAnchor(a)} data-testid="an-download"><Download className="ic" aria-hidden />{t('aud.an.download')}</Button></td>
              </tr>
            ))}</tbody>
          </table></div>
        )}
    </Card>
  );
}
