import { useState } from 'react';
import { Link, useRouter, useSearch } from '@tanstack/react-router';
import { ArrowRight, CalendarDays, Flag, ListChecks, Megaphone, Newspaper, SendHorizontal, Sparkles, TriangleAlert } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { useApiQuery } from '@epms/api-client';
import { Button, Card, CardHeader, Chip, Input, Ring, ScreenState, Skeleton, TableSkeleton, Tabs, Tag, cn } from '@epms/ui';
import { perm } from '@epms/permissions';
import { useSession } from '../../../lib/session';
import { useBilingual } from '../../iam/lib';
import { useFmt } from '../../adm/components';
import { CategoryTile } from '../../lib/lib';
import type { DocumentListItem } from '../../lib/types';
import { PRT_KEY, TaskDue, TaskStatusChip, heroDateLine, taskIcon } from '../lib';
import type { HomeResult, TaskItem, TasksResult, UserCampaign } from '../types';

const TAB_ORDER = ['all', 'attest', 'approve', 'review', 'exc', 'publish', 'info_request', 'case'];

/** My Tasks, the home of every tenant role (M12 §7.1): hero, the merged task feed, my campaigns, the assistant entry and recent updates. */
export function TasksPage() {
  const { flags, can } = useSession();
  const home = useApiQuery<HomeResult>([...PRT_KEY, 'home'], '/prt/home');
  const assistant = !!flags['ai.assistant'] && can(perm('ai.qa'));
  return (
    <div className="page" data-testid="tasks-page">
      <Hero q={home} />
      <div className="grid xl:grid-cols-3 gap-4 mt-4">
        <div className="xl:col-span-2 min-w-0"><TasksCard /></div>
        <div className="flex flex-col gap-4 min-w-0">
          {home.data && home.data.campaigns.length > 0 && <CampaignsCard items={home.data.campaigns} />}
          {assistant && <AssistantCard />}
          <RecentCard />
        </div>
      </div>
    </div>
  );
}

function Hero({ q }: { q: ReturnType<typeof useApiQuery<HomeResult>> }) {
  const { t, i18n } = useTranslation();
  const lang = i18n.language === 'ar' ? 'ar' : 'en';
  if (q.isPending) {
    return (
      <section className="hero" data-testid="hero">
        <Skeleton className="h-4 w-64 opacity-30" /><Skeleton className="h-8 w-80 mt-3 opacity-30" />
        <div className="grid grid-cols-2 md:grid-cols-4 gap-3 mt-5">{[0, 1, 2, 3].map((i) => <Skeleton key={i} className="h-20 opacity-20" />)}</div>
      </section>
    );
  }
  if (q.error) return <Card><ScreenState kind="error" traceId={q.error.traceId} onRetry={() => void q.refetch()} /></Card>;
  const h = q.data;
  const name = lang === 'ar' && h.nameAr ? h.nameAr : h.nameEn;
  return (
    <section className="hero" data-testid="hero">
      <div className="flex flex-col xl:flex-row gap-6 xl:items-center">
        <div className="flex-1 min-w-0">
          <div className="flex items-center gap-2 text-[12.5px] text-[#A8B3BC]" data-testid="hero-date">
            <CalendarDays className="ic" aria-hidden /><span>{heroDateLine(h.today, h.calendar, lang)}</span>
          </div>
          <h2 className="text-[24px] md:text-[28px] font-bold mt-2 leading-tight" data-testid="hero-greeting">{t(`prt.hero.${h.greeting}`, { name })}</h2>
          <p className="text-[14px] text-[#C9D2D8] mt-1" data-testid="hero-attention">
            {h.attention === 0 ? t('prt.hero.caughtUp') : h.overdue > 0 ? t('prt.hero.attentionOverdue', { count: h.attention, overdue: h.overdue }) : t('prt.hero.attention', { count: h.attention })}
          </p>
          <div className="grid grid-cols-2 md:grid-cols-4 gap-3 mt-5" data-testid="hero-stats">
            {h.stats.map((s) => (
              <Link key={s.key} to={s.href as '/'} className="hero-stat block" data-testid="hero-stat" data-key={s.key}>
                <div className="v num">{s.percent ? `${s.value}%` : s.value}</div>
                <div className="l">{t(`prt.stat.${s.key}`)}</div>
              </Link>
            ))}
          </div>
        </div>
        <div className="flex items-center gap-4 xl:ps-6 xl:border-s border-t xl:border-t-0 pt-5 xl:pt-0 border-[#1C2D38]" data-testid="hero-ring">
          <Ring value={h.ring.pct} size={132} stroke={12} color="#00ED64" track="rgba(255,255,255,.12)" label={t('prt.hero.ring')}>
            <div className="text-center"><div className="text-[28px] font-bold num">{h.ring.pct}%</div><div className="text-[11.5px] text-[#A8B3BC]">{t('prt.hero.ringShort')}</div></div>
          </Ring>
          <div className="max-w-[200px]">
            <div className="font-semibold">{t('prt.hero.ring')}</div>
            <p className="text-[12.5px] text-[#A8B3BC] mt-1">{t('prt.hero.ringNote')}</p>
            <p className="text-[12px] text-[#A8B3BC] mt-1 num">{t('prt.hero.ringCount', { done: h.ring.done, total: h.ring.total })}</p>
          </div>
        </div>
      </div>
    </section>
  );
}

function TasksCard() {
  const { t } = useTranslation();
  const search = useSearch({ strict: false }) as { type?: string };
  const [tab, setTab] = useState(search.type && TAB_ORDER.includes(search.type) ? search.type : 'all');
  const q = useApiQuery<TasksResult>([...PRT_KEY, 'tasks'], '/prt/tasks');
  const tabs = q.data?.tabs ?? [{ type: 'all', count: 0 }];
  const current = tabs.some((x) => x.type === tab) ? tab : 'all';
  const items = (q.data?.items ?? []).filter((i) => current === 'all' || i.type === current);
  const total = q.data?.items.length ?? 0;
  return (
    <Card data-testid="tasks-card">
      <CardHeader icon={<ListChecks />} title={t('prt.tasks.title')} count={q.data ? total : undefined} subtitle={t('prt.tasks.sub')} />
      {q.data && total > 0 && (
        <div className="overflow-x-auto">
          <Tabs label={t('prt.tasks.title')} value={current} onChange={setTab} items={tabs.map((x) => {
            const Icon = x.type === 'all' ? ListChecks : taskIcon(x.type);
            return { id: x.type, count: x.count, label: <span className="inline-flex items-center gap-1.5 whitespace-nowrap" data-testid={`task-tab-${x.type}`}><Icon className="ic" aria-hidden />{t(`prt.tab.${x.type}`, { defaultValue: x.type })}</span> };
          })} />
        </div>
      )}
      {q.isPending ? <TableSkeleton rows={5} cols={5} />
        : q.error ? <ScreenState kind="error" traceId={q.error.traceId} onRetry={() => void q.refetch()} />
        : (
          <>
            {q.data.partial.length > 0 && (
              <div className="flex items-start gap-2 px-4 py-3 bg-[var(--warning-soft)] text-[13px] border-b border-[var(--border)]" role="status" data-testid="tasks-partial">
                <TriangleAlert className="ic c-warning mt-0.5" aria-hidden />
                <span>{t('prt.tasks.partial', { sources: q.data.partial.map((p) => t(`prt.tab.${p}`, { defaultValue: p })).join(', ') })}</span>
              </div>
            )}
            {items.length === 0 ? <ScreenState kind="success" title={t('prt.tasks.empty.t')} description={t('prt.tasks.empty.d')} />
              : <TaskList items={items} />}
          </>
        )}
    </Card>
  );
}

function TaskList({ items }: { items: TaskItem[] }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const router = useRouter();
  const go = (href: string) => void router.navigate({ to: href as '/' });
  const Cta = ({ i, block }: { i: TaskItem; block?: boolean }) => (
    <Button size="sm" variant={i.status === 'overdue' ? 'primary' : 'secondary'} className={cn('whitespace-nowrap min-h-[44px] sm:min-h-0', block && 'w-full justify-center')}
      onClick={(e) => { e.stopPropagation(); go(i.href); }} data-testid="task-cta" data-variant={i.status === 'overdue' ? 'primary' : 'secondary'}>
      {t(`prt.cta.${i.cta}`, { defaultValue: i.cta })}<ArrowRight className="ic rtl:-scale-x-100" aria-hidden />
    </Button>
  );
  return (
    <>
      <div className="tbl-wrap hidden sm:block">
        <table className="tbl" data-testid="tasks-table">
          <thead><tr>
            <th>{t('prt.col.document')}</th><th className="hidden 2xl:table-cell">{t('prt.col.task')}</th><th>{t('prt.col.due')}</th>
            <th className="hidden 2xl:table-cell">{t('prt.col.status')}</th><th><span className="sr-only">{t('common.actions')}</span></th>
          </tr></thead>
          <tbody>
            {items.map((i) => {
              const Icon = taskIcon(i.type);
              return (
                <tr key={i.key} className="cursor-pointer" onClick={() => go(i.href)} data-testid="task-row" data-type={i.type} data-code={i.code} data-status={i.status}>
                  <td>
                    {/* A table cell grows to its content: the width cap sits on the block so long step names truncate instead of pushing the CTA out.
                        Task type and status repeat the tab, icon and due cell, so they get their own columns only at 2xl, where the main column has room. */}
                    <div className="flex items-center gap-3 min-w-0 max-w-[260px] xl:max-w-[300px] 2xl:max-w-[280px]">
                      <span className={cn('tile sm', i.tone)} aria-hidden><Icon className="ic" /></span>
                      <div className="min-w-0">
                        <div className="strong truncate" dir="auto">{L(i.titleEn, i.titleAr)}</div>
                        <div className="text-[11.5px] muted flex gap-1.5 min-w-0"><span className="font-mono" dir="ltr">{i.code}</span>{(i.subEn || i.subAr) && <span className="truncate">· {L(i.subEn, i.subAr)}</span>}</div>
                      </div>
                    </div>
                  </td>
                  <td className="hidden 2xl:table-cell"><Tag>{t(`prt.task.${i.type}`, { defaultValue: i.type })}</Tag></td>
                  <td><TaskDue item={i} /></td>
                  <td className="hidden 2xl:table-cell"><TaskStatusChip status={i.status} /></td>
                  <td className="text-end whitespace-nowrap"><Cta i={i} /></td>
                </tr>
              );
            })}
          </tbody>
        </table>
      </div>
      <ul className="sm:hidden divide-y divide-[var(--border)]" data-testid="tasks-cards">
        {items.map((i) => {
          const Icon = taskIcon(i.type);
          return (
            <li key={i.key} className="p-4 flex flex-col gap-2" data-testid="task-card" data-type={i.type} data-status={i.status}>
              <div className="flex items-start gap-3 min-w-0">
                <span className={cn('tile sm', i.tone)} aria-hidden><Icon className="ic" /></span>
                <div className="min-w-0 flex-1">
                  <div className="strong" dir="auto">{L(i.titleEn, i.titleAr)}</div>
                  <div className="text-[11.5px] muted font-mono" dir="ltr">{i.code}</div>
                </div>
              </div>
              <div className="flex flex-wrap items-center gap-2"><Tag>{t(`prt.task.${i.type}`, { defaultValue: i.type })}</Tag>{i.status === 'overdue' && <Chip tone="red" icon={<Flag />} dot={false}>{t('prt.status.overdue')}</Chip>}</div>
              <TaskDue item={i} />
              <Cta i={i} block />
            </li>
          );
        })}
      </ul>
    </>
  );
}

function CampaignsCard({ items }: { items: UserCampaign[] }) {
  const { t } = useTranslation();
  const L = useBilingual();
  return (
    <Card data-testid="my-campaigns">
      <CardHeader icon={<Megaphone />} title={t('prt.campaigns.title')} />
      <ul className="divide-y divide-[var(--border)]">
        {items.map((c) => {
          const pct = c.total ? Math.round((100 * c.done) / c.total) : 0;
          const days = c.due ? Math.round((new Date(c.due).getTime() - Date.now()) / 86_400_000) : null;
          return (
            <li key={c.campaignId} className="flex items-center gap-3 px-4 py-3" data-testid="my-campaign">
              <Ring value={pct} size={64} stroke={7} color={pct === 100 ? 'var(--success)' : 'var(--brand)'} label={L(c.nameEn, c.nameAr)}>
                <span className="text-[13px] font-bold num">{pct}%</span>
              </Ring>
              <div className="min-w-0 flex-1">
                <div className="strong truncate" dir="auto">{L(c.nameEn, c.nameAr)}</div>
                <div className="text-[12px] muted num">{t('prt.campaigns.progress', { done: c.done, total: c.total })}</div>
                {days !== null && (
                  <div className={cn('text-[12px] font-semibold', c.overdue ? 'c-danger' : days <= 3 ? 'text-[var(--warning-ink)]' : 'muted')}>
                    {c.overdue ? t('prt.due.overdue', { count: Math.max(1, -days) }) : days <= 0 ? t('prt.due.today') : t('prt.due.in', { count: days })}
                  </div>
                )}
              </div>
            </li>
          );
        })}
      </ul>
    </Card>
  );
}

/** Entry point to the M22 assistant drawer (flag `ai.assistant`); M12 only collects the question and opens the drawer. */
function AssistantCard() {
  const { t } = useTranslation();
  const [text, setText] = useState('');
  const open = (q: string) => window.dispatchEvent(new CustomEvent('epms:assistant', { detail: { question: q } }));
  const suggestions = [t('prt.assistant.s1'), t('prt.assistant.s2'), t('prt.assistant.s3')];
  return (
    <Card data-testid="assistant-card">
      <CardHeader icon={<span className="tile sm t-violet"><Sparkles className="ic" aria-hidden /></span>} title={t('prt.assistant.title')} subtitle={t('prt.assistant.sub')} />
      <form className="px-4 pb-4 flex flex-col gap-3" onSubmit={(e) => { e.preventDefault(); if (text.trim()) open(text.trim()); }}>
        <div className="flex gap-2">
          <Input value={text} onChange={(e) => setText(e.target.value)} placeholder={t('prt.assistant.placeholder')} aria-label={t('prt.assistant.placeholder')} />
          <Button type="submit" variant="primary" icon={<SendHorizontal className="rtl:-scale-x-100" />} aria-label={t('prt.assistant.send')} disabled={!text.trim()} />
        </div>
        <div className="flex flex-wrap gap-1.5">{suggestions.map((s) => <button key={s} type="button" className="chip chip-outline text-start" onClick={() => open(s)}>{s}</button>)}</div>
      </form>
    </Card>
  );
}

const NEW_DAYS = 60;

function RecentCard() {
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const q = useApiQuery<{ items: DocumentListItem[] }>([...PRT_KEY, 'recent-updates'], '/lib/documents?view=library&scope=mine&status=published&sort=effective&limit=5');
  return (
    <Card data-testid="recent-updates">
      <CardHeader icon={<Newspaper />} title={t('prt.recent.title')} subtitle={t('prt.recent.sub')} />
      {q.isPending ? <div className="p-4 flex flex-col gap-3">{[0, 1, 2].map((i) => <Skeleton key={i} className="h-10" />)}</div>
        : q.error ? <ScreenState kind="error" traceId={q.error.traceId} onRetry={() => void q.refetch()} />
        : q.data.items.length === 0 ? <ScreenState kind="empty" title={t('prt.recent.empty')} />
        : (
          <ul className="divide-y divide-[var(--border)]">
            {q.data.items.map((d) => {
              const fresh = !!d.effectiveDate && (Date.now() - new Date(`${d.effectiveDate}T00:00:00Z`).getTime()) / 86_400_000 < NEW_DAYS;
              return (
                <li key={d.id} data-testid="recent-row">
                  <Link to="/documents/$code" params={{ code: d.code }} className="flex items-center gap-3 px-4 py-3 hover:bg-[var(--surface-2)]">
                    <CategoryTile category={d.category} size="sm" />
                    <div className="min-w-0 flex-1">
                      <div className="strong truncate" dir="auto">{L(d.titleEn, d.titleAr)}</div>
                      <div className="text-[12px] muted num">{[d.versionLabel ? t('lib.versionN', { v: d.versionLabel }) : null, d.effectiveDate ? fmt.day(d.effectiveDate) : null].filter(Boolean).join(' · ')}</div>
                    </div>
                    {fresh && <Chip tone="green" dot={false} data-testid="recent-new">{t('prt.recent.new')}</Chip>}
                  </Link>
                </li>
              );
            })}
          </ul>
        )}
    </Card>
  );
}
