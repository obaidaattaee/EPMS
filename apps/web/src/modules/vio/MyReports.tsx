import { Link } from '@tanstack/react-router';
import { Info, Plus, Siren } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { useApiQuery } from '@epms/api-client';
import { Button, ScreenState, TableSkeleton } from '@epms/ui';
import { useBilingual } from '../iam/lib';
import { useFmt } from '../adm/components';
import { CaseStatusChip, VIO_KEY } from './lib';
import type { MyReport } from './types';

/** My Requests › Reported concerns (M16 §7.1): named reports only — anonymous ones are never listed, not even to their author. */
export function MyReports({ onNew }: { onNew: () => void }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const q = useApiQuery<{ items: MyReport[] }>([...VIO_KEY, 'mine'], '/violations/my-reports');
  return (
    <div data-testid="my-reports">
      <div className="flex items-center gap-3 px-5 py-3">
        <span className="tile t-red"><Siren className="ic" aria-hidden /></span>
        <div className="flex-1 min-w-0"><div className="font-semibold">{t('vio.mine.title')}{q.data && <span className="card-count"> · {q.data.items.length}</span>}</div><div className="text-[12.5px] muted">{t('vio.mine.sub')}</div></div>
        <Button variant="primary" size="sm" onClick={onNew} data-testid="vio-new"><Plus className="ic" aria-hidden />{t('vio.form.title')}</Button>
      </div>
      {q.isPending ? <div className="px-5 pb-4"><TableSkeleton rows={2} cols={5} /></div>
        : q.isError ? <ScreenState kind="error" traceId={q.error.traceId} onRetry={() => void q.refetch()} />
        : q.data.items.length === 0 ? <ScreenState kind="empty" title={t('vio.mine.empty')} description={t('vio.mine.emptyD')} />
        : (
          <div className="tbl-wrap"><table className="tbl">
            <thead><tr><th>{t('vio.col.key')}</th><th>{t('vio.col.category')}</th><th className="hidden md:table-cell">{t('vio.col.document')}</th><th>{t('vio.col.submitted')}</th><th>{t('vio.col.status')}</th></tr></thead>
            <tbody>{q.data.items.map((r) => (
              <tr key={r.ref} data-testid="my-report-row">
                <td><span className="id" dir="ltr">{r.key}</span></td>
                <td className="strong">{L(r.categoryEn, r.categoryAr)}</td>
                <td className="hidden md:table-cell">{r.documentCode ? <span className="id" dir="ltr">{r.documentCode}</span> : <span className="muted">—</span>}</td>
                <td>{fmt.dateOf(r.submittedAt)}</td>
                <td><CaseStatusChip status={r.status} /></td>
              </tr>
            ))}</tbody>
          </table></div>
        )}
      <div className="p-4 border-t border-[var(--border)] text-[12.5px] muted flex flex-wrap items-center gap-2">
        <Info className="ic" aria-hidden /><span>{t('vio.mine.anonNote')}</span>
        <a className="link" href="/speak-up/follow-up" data-testid="vio-followup-link">{t('vio.mine.followUp')}</a>
      </div>
    </div>
  );
}

/** Document header action: "Report a concern" with the document pre-selected (published documents, vio.report). */
export function ReportConcernAction({ detail }: { detail: { document: { code: string; status: string } } }) {
  const { t } = useTranslation();
  const d = detail.document;
  if (d.status !== 'published' && d.status !== 'under_revision') return null;
  return (
    <Link to="/$page" params={{ page: 'requests' }} search={{ section: 'reports', modal: 'report', doc: d.code }} className="btn btn-ghost btn-sm" data-testid="doc-report-concern">
      <Siren className="ic" aria-hidden />{t('vio.form.title')}
    </Link>
  );
}
