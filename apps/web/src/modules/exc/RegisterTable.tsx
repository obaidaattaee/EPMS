import { Link } from '@tanstack/react-router';
import { Flag } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { Avatar } from '@epms/ui';
import { useBilingual } from '../iam/lib';
import { useFmt } from '../adm/components';
import { ExcStatusChip, RiskChip, useDaysText } from './lib';
import type { ExcRow } from './types';

/** Exceptions table shared by the register and My requests: id, title, document §clauses, requester, risk, expiry, status. */
export function RegisterTable({ rows, compact }: { rows: ExcRow[]; compact?: boolean }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const daysText = useDaysText();
  return (
    <div className="tbl-wrap">
      <table className="tbl" data-testid="exc-table">
        <thead><tr>
          <th>{t('exc.f.id')}</th><th>{t('exc.f.title')}</th><th className="hidden lg:table-cell">{t('exc.f.document')}</th>
          {!compact && <th className="hidden md:table-cell">{t('exc.f.requester')}</th>}
          <th>{t('exc.f.risk')}</th><th className="hidden md:table-cell">{t('exc.f.expiry')}</th><th>{t('exc.f.status')}</th>
        </tr></thead>
        <tbody>
          {rows.map((e) => {
            const soon = e.status === 'approved' && e.daysLeft <= 30;
            return (
              <tr key={e.id} data-testid="exc-row" data-code={e.code} data-status={e.status}>
                <td><Link to="/exceptions/$code" params={{ code: e.code }} className="id hover:underline" dir="ltr" data-testid="exc-link">{e.code}</Link></td>
                <td className="max-w-[260px]"><div className="strong truncate" dir="auto" title={e.compensatingControls.join('; ')}>{L(e.titleEn, e.titleAr)}</div>
                  {e.renewalOfCode && <div className="text-[11.5px] muted">{t('exc.renewalOf', { code: e.renewalOfCode })}</div>}</td>
                <td className="hidden lg:table-cell"><span className="id" dir="ltr">{e.documentCode}{e.clauses.length ? ` §${e.clauses.join(', §')}` : ''}</span></td>
                {!compact && <td className="hidden md:table-cell">{e.requester && <span className="inline-flex items-center gap-2"><Avatar name={L(e.requester.nameEn, e.requester.nameAr)} seed={e.requester.id} size="sm" /><span className="truncate">{L(e.requester.nameEn, e.requester.nameAr)}</span></span>}</td>}
                <td><RiskChip level={e.riskLevel} score={e.riskScore} /></td>
                <td className="hidden md:table-cell">
                  <span className={soon ? 'font-semibold text-[var(--warning-ink)]' : undefined}>{fmt.day(e.expiryDate)}</span>
                  {e.status === 'approved' && <div className="text-[11px] muted">{daysText(e.daysLeft)}</div>}
                </td>
                <td><ExcStatusChip status={e.status} />{e.status === 'expired' && <span className="flag ms-1" role="img" aria-label={t('exc.needsAction')}><Flag className="ic" aria-hidden /></span>}</td>
              </tr>
            );
          })}
        </tbody>
      </table>
    </div>
  );
}
