import { useMemo, useState } from 'react';
import { Link, useNavigate, useSearch } from '@tanstack/react-router';
import { FileText, FileWarning, Flag, Gauge, Inbox, Search, Timer } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { useApiQuery } from '@epms/api-client';
import { perm } from '@epms/permissions';
import { Card, Chip, Input, KpiSkeleton, KpiTile, ScreenState, TableSkeleton, Tabs } from '@epms/ui';
import { useBilingual } from '../../iam/lib';
import { useSession } from '../../../lib/session';
import { ClassChip } from '../../versions/components';
import { FastTrackChip, PersonLine, SlaLabel, StepProgress } from '../components';
import { WF_KEY, byDue } from '../lib';
import type { InboxResult } from '../types';
import { useFmt } from '../../adm/components';
import { RiskChip, parseRiskLabel, parseSubtitle } from '../../exc/lib';

/** Approvals inbox (M08 §7.3): KPIs, Documents tab sorted by SLA, extra tabs from IApprovalInboxSource (M14 exceptions). */
export function ApprovalsPage() {
  const { t } = useTranslation();
  const L = useBilingual();
  const navigate = useNavigate();
  const { can } = useSession();
  const q = useApiQuery<InboxResult>([...WF_KEY, 'mine'], '/wf/tasks/mine');
  const [needle, setNeedle] = useState('');
  const docsAllowed = can(perm('wf.review_approve'));
  const extraTabs = (q.data?.tabs ?? []).filter((x) => x.key !== 'documents');
  // ?tab=exceptions (links from notifications and My Tasks); an unknown or unavailable tab falls back to the first one.
  const search = useSearch({ from: '/$page' }) as { tab?: string };
  const allowed = [...(docsAllowed ? ['documents'] : []), ...extraTabs.map((x) => x.key)];
  const current = search.tab && allowed.includes(search.tab) ? search.tab : (docsAllowed ? 'documents' : extraTabs[0]?.key ?? 'documents');
  const setTab = (v: string) => void navigate({ to: '/$page', params: { page: 'approvals' }, search: { tab: v }, replace: true });
  // An extra tab's rows come from its IApprovalInboxSource only when asked for (`?kind=`), so the documents view stays cheap.
  const isExtra = current !== 'documents';
  const xq = useApiQuery<InboxResult>([...WF_KEY, 'mine', current], `/wf/tasks/mine?kind=${encodeURIComponent(current)}`, { enabled: isExtra });

  const rows = useMemo(() => {
    const n = needle.trim().toLowerCase();
    return byDue((q.data?.items ?? []).filter((r) => !n || [r.titleEn, r.titleAr, r.documentCode, r.code].some((x) => x.toLowerCase().includes(n))));
  }, [q.data, needle]);
  const k = q.data?.kpis;
  const avg = k?.avgTurnaroundDays;
  const prev = k?.prevAvgTurnaroundDays;
  const trend = avg != null && prev != null ? { dir: avg < prev ? 'down' as const : avg > prev ? 'up' as const : 'flat' as const, text: t('wf.k.days', { n: (avg - prev).toFixed(1) }) } : undefined;
  const spark = (k?.spark ?? []).filter((x): x is number => x != null);

  const items = [
    ...(docsAllowed ? [{ id: 'documents', label: <><FileText className="ic" aria-hidden />{t('wf.tab.documents')}</>, count: q.data?.items.filter((r) => r.mine).length ?? 0 }] : []),
    ...extraTabs.map((x) => ({ id: x.key, label: <><FileWarning className="ic" aria-hidden />{t(`wf.tab.${x.key}`)}</>, count: x.count })),
  ];

  return (
    <div className="page">
      <div className="page-h"><div><h2 className="page-title">{t('nav.approvals')}</h2><p className="page-sub">{t('wf.inbox.sub')}</p></div></div>
      <div className="grid grid-cols-2 lg:grid-cols-4 gap-4" data-testid="wf-kpis">
        {q.isPending ? [0, 1, 2, 3].map((i) => <KpiSkeleton key={i} />) : (
          <>
            <KpiTile label={t('wf.k.pending')} value={k?.pending ?? 0} icon={<Inbox />} tone="navy" />
            <KpiTile label={t('wf.k.dueSoon')} value={k?.dueSoon ?? 0} icon={<Timer />} tone="amber" />
            <KpiTile label={t('wf.k.overdue')} value={k?.overdue ?? 0} icon={<Flag />} tone="red" />
            <KpiTile label={t('wf.k.avg')} value={avg != null ? t('wf.k.days', { n: avg.toFixed(1) }) : '—'} icon={<Gauge />} tone="green" trend={trend} spark={spark.length > 1 ? spark : undefined} />
          </>
        )}
      </div>
      <Card className="mt-4">
        {items.length > 0 && <Tabs label={t('nav.approvals')} value={current} onChange={setTab} items={items} />}
        <div className="toolbar px-4 py-3 border-b border-[var(--border)]">
          <div className="relative max-w-sm w-full">
            <Search className="ic absolute top-1/2 -translate-y-1/2 start-3 muted pointer-events-none" aria-hidden />
            <Input type="search" value={needle} onChange={(e) => setNeedle(e.target.value)} placeholder={t('wf.inbox.search')} aria-label={t('wf.inbox.search')} className="ps-9" data-testid="wf-search" />
          </div>
        </div>
        {isExtra ? (
          xq.isPending ? <TableSkeleton rows={5} cols={5} /> : xq.error ? <ScreenState kind="error" traceId={xq.error.traceId} onRetry={() => void xq.refetch()} />
            : <ExtraTab rows={(xq.data.extra ?? []).filter((r) => !needle.trim() || [r.code, r.titleEn ?? '', r.titleAr ?? ''].some((x) => x.toLowerCase().includes(needle.trim().toLowerCase())))} />
        ) : q.isPending ? <TableSkeleton rows={5} cols={5} /> : q.error ? <ScreenState kind="error" traceId={q.error.traceId} onRetry={() => void q.refetch()} /> : rows.length === 0 ? (
          <ScreenState kind="empty" title={needle ? t('wf.inbox.noMatch') : t('wf.inbox.empty')} description={needle ? undefined : t('wf.inbox.emptyD')} />
        ) : (
          <div className="tbl-wrap">
            <table className="tbl" data-testid="wf-inbox">
              <thead><tr>
                <th>{t('wf.col.document')}</th><th className="hidden md:table-cell">{t('wf.col.step')}</th><th className="hidden lg:table-cell">{t('wf.col.class')}</th>
                <th className="hidden lg:table-cell">{t('wf.col.author')}</th><th>{t('wf.col.sla')}</th><th><span className="sr-only">{t('common.actions')}</span></th>
              </tr></thead>
              <tbody>
                {rows.map((r) => (
                  <tr key={r.taskId} className="cursor-pointer" onClick={() => void navigate({ to: '/approvals/$taskId', params: { taskId: r.code } })} data-testid="wf-row" data-code={r.code}>
                    <td className="max-w-[340px]">
                      <div className="flex items-center gap-2 min-w-0"><span className="strong truncate">{L(r.titleEn, r.titleAr)}</span>{r.fastTrack && <FastTrackChip />}</div>
                      <div className="text-[11.5px] muted font-mono" dir="ltr">{r.documentCode}{r.label ? ` · ${r.label}` : ''}</div>
                      {!r.mine && <Chip tone="outline" dot={false} className="mt-1">{t('wf.inbox.readOnly')}</Chip>}
                      {r.delegatedFrom && <div className="text-[11.5px] muted">{t('wf.forPerson', { name: L(r.delegatedFrom.nameEn, r.delegatedFrom.nameAr) })}</div>}
                    </td>
                    <td className="hidden md:table-cell"><div className="text-[13px]">{L(r.stepNameEn, r.stepNameAr)}</div><StepProgress stepNo={r.stepNo} stepCount={r.stepCount} /></td>
                    <td className="hidden lg:table-cell"><ClassChip value={r.changeClass} /></td>
                    <td className="hidden lg:table-cell"><PersonLine p={r.author} /></td>
                    <td><SlaLabel dueAt={r.dueAt} paused={r.paused} /></td>
                    <td className="text-end">
                      <Link to="/approvals/$taskId" params={{ taskId: r.code }} className="btn btn-primary btn-sm" onClick={(e) => e.stopPropagation()}>{r.mine ? t('wf.review') : t('wf.open')}</Link>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Card>
    </div>
  );
}

/** `DOC §x|start|expiry` → "DOC §x · 1 Jan 2027 – 30 Jun 2027". */
function ExtraSubtitle({ text }: { text: string | null }) {
  const fmt = useFmt();
  const p = parseSubtitle(text);
  if (!p) return null;
  return <div className="text-[11.5px] muted"><span dir="ltr">{p.doc}</span>{p.start && p.expiry && <> · {fmt.day(p.start)} – {fmt.day(p.expiry)}</>}</div>;
}

/** Rows from other modules' inbox sources (e.g. M14 exceptions): id, title, risk, due and a Decide link. */
function ExtraTab({ rows }: { rows: InboxResult['extra'] & object }) {
  const { t } = useTranslation();
  const L = useBilingual();
  if (!rows.length) return <ScreenState kind="empty" title={t('wf.inbox.empty')} />;
  return (
    <div className="tbl-wrap">
      <table className="tbl">
        <thead><tr><th>{t('wf.col.id')}</th><th>{t('wf.col.title')}</th><th>{t('wf.col.risk')}</th><th>{t('wf.col.sla')}</th><th><span className="sr-only">{t('common.actions')}</span></th></tr></thead>
        <tbody>
          {rows.map((r) => (
            <tr key={r.id}>
              <td><span className="id" dir="ltr">{r.code}</span></td>
              <td><div className="strong truncate max-w-[280px]" dir="auto">{L(r.titleEn, r.titleAr)}</div><ExtraSubtitle text={r.subtitle} /></td>
              <td>{(() => { const risk = parseRiskLabel(r.riskLabel); return risk ? <RiskChip level={risk.level} score={risk.score} /> : r.riskLabel && <Chip tone="slate">{r.riskLabel}</Chip>; })()}</td>
              <td><SlaLabel dueAt={r.dueAt} /></td>
              <td className="text-end"><Link className="btn btn-secondary btn-sm" to={r.link} data-testid="extra-decide" data-code={r.code}>{t('wf.decide')}</Link></td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
