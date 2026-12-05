import { useMemo, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { GitCompare, History, Lock, RotateCcw, Undo2 } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiList, useApiQuery } from '@epms/api-client';
import { Avatar, Button, Callout, Card, CardHeader, Chip, Field, ScreenState, Select, TableSkeleton, Tag, toast, cn } from '@epms/ui';
import { Page } from '../../../pages/system';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import { ConfirmModal, useFmt } from '../components';
import type { ConfigDiffDto, ConfigVersionDto, DiffLineDto, RollbackPreviewDto } from '../types';

const AREA_TONE: Record<string, string> = {
  org: 't-teal', doc_types: 't-navy', metadata: 't-violet', taxonomy: 't-violet', calendar: 't-gold', reminders: 't-sky', branding: 't-rose', security: 't-amber', workflow: 't-green', ai: 't-slate',
};

/** A YAML diff, always left-to-right (it is code); each line says whether it was added or removed for screen readers. */
export function DiffView({ lines, label }: { lines: DiffLineDto[]; label: string }) {
  const { t } = useTranslation();
  const changed = lines.filter((l) => l.op !== ' ').length;
  return (
    <div>
      <div className="text-[12px] muted mb-1" role="status">{changed === 0 ? t('adm.ch.noChanges') : t('adm.ch.changedLines', { count: changed })}</div>
      <pre dir="ltr" role="region" aria-label={label} tabIndex={0} className="font-mono text-[12px] leading-5 rounded-lg border border-[var(--border)] bg-[var(--surface-2)] p-3 overflow-auto max-h-[460px] text-start" data-testid="diff">
        {lines.map((l, i) => (
          <div key={i} className={cn('px-2 -mx-2 whitespace-pre', l.op === '+' && 'diff-ins no-underline block', l.op === '-' && 'diff-del block')}>
            <span className="sr-only">{l.op === '+' ? t('adm.ch.added') : l.op === '-' ? t('adm.ch.removed') : ''}</span>
            <span aria-hidden className="select-none opacity-60">{l.op === ' ' ? '  ' : `${l.op} `}</span>{l.text}
          </div>
        ))}
      </pre>
    </div>
  );
}

export function ConfigHistoryPage() {
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const onError = useApiErrorToast();
  const qc = useQueryClient();
  const [area, setArea] = useState('');
  const areas = useApiQuery<string[]>(['adm', 'config-areas'], '/adm/config-versions/areas', { staleTime: 600_000 });
  const list = useApiList<ConfigVersionDto>(['adm', 'config-versions', area], `/adm/config-versions${area ? `?area=${area}` : ''}`, 30);
  const versions = useMemo(() => list.data?.pages.flatMap((p) => p.items) ?? [], [list.data]);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const selected = versions.find((v) => v.id === selectedId) ?? versions[0] ?? null;
  const [against, setAgainst] = useState('');
  const siblings = selected ? versions.filter((v) => v.area === selected.area && v.objectKey === selected.objectKey && v.id !== selected.id) : [];
  const diff = useApiQuery<ConfigDiffDto>(['adm', 'config-diff', selected?.id, against], `/adm/config-versions/${selected?.id}/diff${against ? `?against=${against}` : ''}`, { enabled: !!selected });
  const [confirm, setConfirm] = useState<RollbackPreviewDto | null>(null);
  const [busy, setBusy] = useState(false);
  const canRollback = !!selected?.restorable && selected.versionNo > 1;

  const openRollback = async () => {
    if (!selected) return;
    setBusy(true);
    try { setConfirm(await api.get<RollbackPreviewDto>(`/adm/config-versions/${selected.id}/rollback-preview`)); } catch (e) { onError(e); } finally { setBusy(false); }
  };
  const rollback = async () => {
    if (!confirm) return;
    setBusy(true);
    try {
      const created = await api.post<ConfigVersionDto>(`/adm/config-versions/${confirm.version.id}/rollback`);
      toast.success(t('adm.ch.rolledBack', { n: created.versionNo }));
      setConfirm(null);
      setSelectedId(created.id);
      setAgainst('');
      await qc.invalidateQueries({ queryKey: ['adm'] });
    } catch (e) { onError(e); } finally { setBusy(false); }
  };

  return (
    <Page title={t('nav.config-history')} subtitle={t('adm.ch.sub')}>
      <div className="grid xl:grid-cols-[420px_1fr] gap-4">
        <Card className="min-w-0">
          <CardHeader title={t('adm.ch.timeline')} icon={<History />} actions={
            <Select aria-label={t('adm.ch.area')} className="input-sm w-auto" value={area} onChange={(e) => { setArea(e.target.value); setSelectedId(null); setAgainst(''); }} data-testid="area-filter"
              options={[{ value: '', label: t('adm.ch.allAreas') }, ...(areas.data ?? []).map((a) => ({ value: a, label: t(`adm.ch.areaName.${a}`) }))]} />
          } />
          {list.isPending ? <TableSkeleton rows={8} cols={2} /> : list.error ? <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /> : versions.length === 0 ? (
            <ScreenState kind="empty" title={t('adm.ch.empty')} />
          ) : (
            <div className="p-3 max-h-[720px] overflow-y-auto">
              <ol className="flex flex-col gap-1" data-testid="versions">
                {versions.map((v) => {
                  const on = selected?.id === v.id;
                  return (
                    <li key={v.id}>
                      <button type="button" aria-current={on ? 'true' : undefined} onClick={() => { setSelectedId(v.id); setAgainst(''); }}
                        className={cn('w-full text-start flex gap-3 p-2.5 rounded-lg hover:bg-[var(--surface-2)]', on && 'bg-[var(--feature)]')}>
                        <span className={cn('tile sm shrink-0', AREA_TONE[v.area] ?? 't-slate')} aria-hidden>{v.rollbackOf ? <Undo2 className="ic" /> : <History className="ic" />}</span>
                        <span className="min-w-0 flex-1">
                          <span className="block text-[13px] font-semibold truncate">{L(v.summaryEn, v.summaryAr)}</span>
                          <span className="block text-[11.5px] muted truncate">
                            {t(`adm.ch.areaName.${v.area}`)} · <span dir="ltr">{v.objectKey}</span> · {t('adm.ch.vN', { n: v.versionNo })}
                          </span>
                          <span className="block text-[11.5px] muted">{v.changedByName ?? t('adm.ch.system')} · {fmt.dateTime(v.changedAt)}</span>
                        </span>
                      </button>
                    </li>
                  );
                })}
              </ol>
              {list.hasNextPage && <div className="flex justify-center mt-2"><Button size="sm" loading={list.isFetchingNextPage} onClick={() => void list.fetchNextPage()}>{t('common.loadMore')}</Button></div>}
            </div>
          )}
        </Card>

        <Card className="min-w-0" data-testid="version-detail">
          {!selected ? <ScreenState kind="empty" title={t('adm.ch.pick')} /> : (
            <>
              <div className="card-h flex-wrap">
                <span className={cn('tile sm', AREA_TONE[selected.area] ?? 't-slate')} aria-hidden><GitCompare className="ic" /></span>
                <div className="flex-1 min-w-0">
                  <h3 className="card-title">{L(selected.summaryEn, selected.summaryAr)}</h3>
                  <p className="card-sub flex flex-wrap gap-2 items-center">
                    <Tag>{t(`adm.ch.areaName.${selected.area}`)}</Tag><span dir="ltr">{selected.objectKey}</span><Chip tone="navy" dot={false}>{t('adm.ch.vN', { n: selected.versionNo })}</Chip>
                    {!selected.restorable && <Chip tone="slate" icon={<Lock />} dot={false}>{t('adm.ch.readOnly')}</Chip>}
                  </p>
                </div>
                {canRollback && <Button icon={<RotateCcw />} loading={busy && !confirm} onClick={() => void openRollback()} data-testid="rollback">{t('adm.ch.rollback', { n: selected.versionNo - 1 })}</Button>}
              </div>
              <div className="card-b flex flex-col gap-4">
                <div className="flex items-center gap-3 flex-wrap">
                  <Avatar name={selected.changedByName ?? t('adm.ch.system')} seed={selected.changedBy ?? 'system'} size="sm" />
                  <span className="text-[13px]">{t('adm.ch.changedBy', { name: selected.changedByName ?? t('adm.ch.system'), at: fmt.dateTime(selected.changedAt) })}</span>
                </div>
                {siblings.length > 0 && (
                  <div className="max-w-xs">
                    <Field label={t('adm.ch.compareWith')}>{(id) => (
                      <Select id={id} value={against} onChange={(e) => setAgainst(e.target.value)} data-testid="compare-with"
                        options={[{ value: '', label: t('adm.ch.previous') }, ...siblings.map((s) => ({ value: s.id, label: `${t('adm.ch.vN', { n: s.versionNo })} · ${fmt.dateTime(s.changedAt)}` }))]} />
                    )}</Field>
                  </div>
                )}
                {diff.isPending ? <TableSkeleton rows={8} cols={1} /> : diff.error ? <ScreenState kind="error" traceId={diff.error.traceId} onRetry={() => void diff.refetch()} /> : diff.data && (
                  <>
                    <p className="text-[12.5px] text-2">{diff.data.against
                      ? t('adm.ch.diffOf', { a: Math.min(diff.data.against.versionNo, selected.versionNo), b: Math.max(diff.data.against.versionNo, selected.versionNo) })
                      : t('adm.ch.firstVersion')}</p>
                    <DiffView lines={diff.data.lines} label={t('adm.ch.diffLabel', { n: selected.versionNo })} />
                  </>
                )}
                {!selected.restorable && <Callout icon={<Lock />}>{t('adm.ch.readOnlyD')}</Callout>}
              </div>
            </>
          )}
        </Card>
      </div>
      <ConfirmModal open={!!confirm} busy={busy} title={confirm ? t('adm.ch.confirmT', { n: confirm.target.versionNo }) : ''} confirmLabel={t('adm.ch.confirmBtn')}
        body={confirm ? t('adm.ch.confirmD', { summary: L(confirm.target.summaryEn, confirm.target.summaryAr) }) : undefined} onClose={() => setConfirm(null)} onConfirm={() => void rollback()}>
        {confirm && <div className="mt-3"><DiffView lines={confirm.lines} label={t('adm.ch.confirmDiff')} /></div>}
      </ConfirmModal>
    </Page>
  );
}
