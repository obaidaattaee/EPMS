import { useEffect, useMemo, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { Bell, Mail, MessageSquare, SlidersHorizontal, Smartphone, type LucideIcon } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiList, useApiQuery } from '@epms/api-client';
import { Button, Card, PillTabs, ScreenState, Select, TableSkeleton, Tabs, toast, cn } from '@epms/ui';
import { useSection } from '../../adm/components';
import { useApiErrorToast } from '../../iam/lib';
import { NTF_KEY, NotificationRow, useMarkAllRead, useOpenNotification } from '../components';
import { PREF_CATEGORIES } from '../lib';
import type { InboxFilter, InboxItemDto, InboxPageDto, PreferenceMatrixDto, PreferenceUpdate } from '../types';

const SECTIONS = ['inbox', 'prefs'] as const;
const CHANNEL_ICONS: Record<string, LucideIcon> = { email: Mail, inapp: Bell, teams: MessageSquare, slack: MessageSquare, push: Smartphone };

/** The notification centre (M07 §7.2): Inbox | Preferences (`?section=`). */
export function NotificationsPage() {
  const { t } = useTranslation();
  const [section, go] = useSection('notifications', SECTIONS);
  return (
    <div className="page max-w-[1100px]">
      <div className="page-h">
        <div><h2 className="page-title">{t('nav.notifications')}</h2><p className="page-sub">{t('ntf.sub')}</p></div>
        <PillTabs label={t('nav.notifications')} value={section} onChange={(id) => go(id as (typeof SECTIONS)[number])}
          items={[{ id: 'inbox', label: t('ntf.inbox'), testId: 'sec-inbox' }, { id: 'prefs', label: t('ntf.prefs'), testId: 'sec-prefs' }]} />
      </div>
      {section === 'inbox' ? <InboxCard /> : <PreferencesCard />}
    </div>
  );
}

function InboxCard() {
  const { t } = useTranslation();
  const [filter, setFilter] = useState<InboxFilter>('all');
  const list = useApiList<InboxItemDto>([...NTF_KEY, 'inbox', filter], `/ntf/inbox?filter=${filter}`, 20);
  const open = useOpenNotification();
  const markAll = useMarkAllRead();
  // The first page also carries the tab counts (InboxPageDto).
  const first = list.data?.pages[0] as unknown as InboxPageDto | undefined;
  const counts = { all: first?.all, unread: first?.unread, mentions: first?.mentions };
  const items = useMemo(() => list.data?.pages.flatMap((p) => p.items) ?? [], [list.data]);

  // Infinite scroll: load the next page when the sentinel scrolls into view.
  const sentinel = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const el = sentinel.current;
    if (!el || !list.hasNextPage || typeof IntersectionObserver === 'undefined') return;
    const io = new IntersectionObserver((entries) => { if (entries[0]?.isIntersecting && !list.isFetchingNextPage) void list.fetchNextPage(); }, { rootMargin: '200px' });
    io.observe(el);
    return () => io.disconnect();
  }, [list.hasNextPage, list.isFetchingNextPage, list]);

  const emptyKey = filter === 'unread' ? 'ntf.emptyUnread' : filter === 'mentions' ? 'ntf.emptyMentions' : 'ntf.emptyAll';
  return (
    <Card data-testid="inbox">
      <div className="flex items-center border-b border-[var(--border)] pe-2">
        <div className="flex-1 min-w-0 [&_.tabs]:shadow-none [&_.tabs]:overflow-y-hidden">
          <Tabs label={t('ntf.inbox')} value={filter} onChange={(id) => setFilter(id as InboxFilter)}
            items={(['all', 'unread', 'mentions'] as const).map((f) => ({ id: f, label: t(`ntf.f.${f}`), count: counts[f] }))} />
        </div>
        {(counts.unread ?? 0) > 0 && (
          <button type="button" className="text-[12.5px] c-brand font-semibold px-3 hover:underline whitespace-nowrap" onClick={() => void markAll()} data-testid="inbox-mark-all">
            {t('hdr.markAll')}
          </button>
        )}
      </div>
      {list.isPending ? <TableSkeleton rows={6} cols={2} /> : list.error ? (
        <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} />
      ) : items.length === 0 ? (
        <ScreenState kind={filter === 'all' ? 'success' : 'empty'} title={t(emptyKey)} description={t(`${emptyKey}D`)} />
      ) : (
        <div role="list" aria-label={t('ntf.inbox')}>
          {items.map((n) => <div role="listitem" key={n.id}><NotificationRow n={n} onOpen={(x) => void open(x)} /></div>)}
          <div ref={sentinel} />
          {list.hasNextPage && <div className="flex justify-center p-3"><Button size="sm" variant="secondary" loading={list.isFetchingNextPage} onClick={() => void list.fetchNextPage()}>{t('common.loadMore')}</Button></div>}
        </div>
      )}
    </Card>
  );
}

function PreferencesCard() {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const errToast = useApiErrorToast();
  const prefs = useApiQuery<PreferenceMatrixDto>([...NTF_KEY, 'prefs'], '/ntf/preferences');
  const [draft, setDraft] = useState<PreferenceMatrixDto | null>(null);
  const [saving, setSaving] = useState(false);
  useEffect(() => { if (prefs.data) setDraft(prefs.data); }, [prefs.data]);

  if (prefs.isPending || !draft) {
    return prefs.error
      ? <Card><ScreenState kind="error" traceId={prefs.error.traceId} onRetry={() => void prefs.refetch()} /></Card>
      : <Card><TableSkeleton rows={6} cols={4} /></Card>;
  }
  const rows = PREF_CATEGORIES.map((c) => draft.rows.find((r) => r.category === c)).filter((r): r is NonNullable<typeof r> => !!r);
  const dirty = JSON.stringify(draft.rows) !== JSON.stringify(prefs.data!.rows);

  const toggle = (category: string, channel: string, enabled: boolean) => setDraft((d) => d && {
    ...d, rows: d.rows.map((r) => r.category !== category ? r : { ...r, channels: r.channels.map((c) => (c.channel === channel ? { ...c, enabled } : c)) }),
  });
  const frequency = (category: string, value: 'immediate' | 'digest') => setDraft((d) => d && { ...d, rows: d.rows.map((r) => (r.category === category ? { ...r, frequency: value } : r)) });

  const save = async () => {
    setSaving(true);
    try {
      const body: { rows: PreferenceUpdate[] } = {
        rows: draft.rows.filter((r) => !r.mandatory).map((r) => ({ category: r.category, frequency: r.frequency, channels: Object.fromEntries(r.channels.map((c) => [c.channel, c.enabled])) })),
      };
      const res = await api.put<PreferenceMatrixDto>('/ntf/preferences', body);
      qc.setQueryData([...NTF_KEY, 'prefs'], res.data);
      toast.success(t('toast.saved'));
    } catch (e) { errToast(e); } finally { setSaving(false); }
  };

  return (
    <Card data-testid="prefs">
      <div className="card-h">
        <span className="tile t-navy" aria-hidden><SlidersHorizontal className="ic" /></span>
        <div className="flex-1 min-w-0"><h3 className="card-title">{t('ntf.prefs')}</h3><p className="card-sub">{t('ntf.prefsD')}</p></div>
      </div>
      <div className="tbl-wrap">
        <table className="tbl">
          <caption className="sr-only">{t('ntf.prefs')}</caption>
          <thead>
            <tr>
              <th scope="col">{t('ntf.category')}</th>
              {draft.channels.map((ch) => {
                const Icon = CHANNEL_ICONS[ch] ?? Bell;
                return <th scope="col" key={ch} className="text-center"><span className="inline-flex items-center gap-1.5"><Icon className="ic" aria-hidden />{t(`ntf.ch.${ch}`)}</span></th>;
              })}
              <th scope="col">{t('ntf.frequency')}</th>
            </tr>
          </thead>
          <tbody>
            {rows.map((r) => (
              <tr key={r.category} data-category={r.category}>
                <th scope="row">
                  <div className="strong">{t(`ntf.cat.${r.category}`)}</div>
                  {r.mandatory && <div className="text-[11.5px] muted">{t('ntf.mandatory')}</div>}
                </th>
                {draft.channels.map((ch) => {
                  const cell = r.channels.find((c) => c.channel === ch);
                  return (
                    <td key={ch} className="text-center">
                      <input type="checkbox" role="switch" className="switch" checked={cell?.enabled ?? false} disabled={cell?.locked}
                        aria-label={t('ntf.switchLabel', { category: t(`ntf.cat.${r.category}`), channel: t(`ntf.ch.${ch}`) })}
                        onChange={(e) => toggle(r.category, ch, e.target.checked)} data-testid={`pref-${r.category}-${ch}`} />
                    </td>
                  );
                })}
                <td>
                  <Select className={cn('input-sm !w-auto')} value={r.mandatory ? 'immediate' : r.frequency} disabled={r.mandatory}
                    aria-label={t('ntf.freqLabel', { category: t(`ntf.cat.${r.category}`) })} data-testid={`freq-${r.category}`}
                    onChange={(e) => frequency(r.category, e.target.value as 'immediate' | 'digest')}
                    options={[{ value: 'immediate', label: t('ntf.immediate') }, { value: 'digest', label: t('ntf.digest') }]} />
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <div className="sticky-bar">
        <span className="text-[12.5px] muted self-center">{t('ntf.langNote', { language: t(`ntf.lang.${draft.language}`) })}</span>
        <Button variant="primary" loading={saving} disabled={!dirty} onClick={() => void save()} data-testid="prefs-save">{t('ntf.saveChanges')}</Button>
      </div>
    </Card>
  );
}
