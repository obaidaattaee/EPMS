import { useState } from 'react';
import { useNavigate } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { Bell } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { IconButton, Popover, ScreenState, Skeleton, cn } from '@epms/ui';
import { useSession } from '../../lib/session';
import { absoluteTime, badgeText, iconFor, inAppPath, relativeTime } from './lib';
import type { InboxItemDto, InboxPageDto } from './types';

export const NTF_KEY = ['ntf'] as const;
const POLL_MS = 60_000;

/** The header badge count: polled every 60 s (M07 §6). */
export function useUnreadCount(enabled = true) {
  return useApiQuery<{ count: number }>([...NTF_KEY, 'unread'], '/ntf/inbox/unread-count', { enabled, refetchInterval: POLL_MS, refetchIntervalInBackground: false });
}

/** Marks an item read (if unread) and opens its deep link: in place on the same host, otherwise a full load. */
export function useOpenNotification() {
  const navigate = useNavigate();
  const qc = useQueryClient();
  return async (n: InboxItemDto) => {
    if (!n.read) {
      try { await api.post(`/ntf/inbox/${n.id}/read`); } catch { /* opening still works; the badge catches up on the next poll */ }
      void qc.invalidateQueries({ queryKey: NTF_KEY });
    }
    const path = inAppPath(n.deepLink, window.location.origin);
    if (path) void navigate({ to: path });
    else window.location.assign(n.deepLink);
  };
}

export function useMarkAllRead() {
  const qc = useQueryClient();
  return async () => {
    await api.post('/ntf/inbox/read-all');
    await qc.invalidateQueries({ queryKey: NTF_KEY });
  };
}

/** One notification: tone tile, title in the user's language (semibold when unread), relative time (absolute on hover), unread dot. */
export function NotificationRow({ n, onOpen, compact }: { n: InboxItemDto; onOpen: (n: InboxItemDto) => void; compact?: boolean }) {
  const { i18n } = useTranslation();
  const { me } = useSession();
  const lang = i18n.language;
  const Icon = iconFor(n.icon);
  const title = lang === 'ar' ? n.titleAr || n.titleEn : n.titleEn;
  return (
    <a href={n.deepLink} data-testid="ntf-row" data-read={n.read || undefined}
      onClick={(e) => { if (e.metaKey || e.ctrlKey || e.shiftKey || e.button !== 0) return; e.preventDefault(); onOpen(n); }}
      className={cn('flex items-center border-b border-[var(--border)] hover:bg-[var(--surface-2)] focus-visible:bg-[var(--surface-2)] outline-none',
        compact ? 'gap-3 px-4 py-3' : 'gap-4 px-5 py-4')}>
      <span className={cn('tile shrink-0', compact && 'sm', n.tone)} aria-hidden><Icon className="ic" /></span>
      <span className="flex-1 min-w-0">
        <span className={cn('block leading-snug', compact ? 'text-[13px]' : 'text-[14px]', !n.read && 'font-semibold')}>{title}</span>
        <time className={cn('block muted mt-0.5', compact ? 'text-[11.5px]' : 'text-[12px]')} dateTime={n.createdAt} title={absoluteTime(n.createdAt, lang, me?.tenant.timeZone)}>
          {relativeTime(n.createdAt, lang)}
        </time>
      </span>
      {!n.read && <span className="dot-s bg-brand shrink-0" aria-hidden />}
    </a>
  );
}

/** Header bell (M07 §7.1): count dot, latest 8, mark all read, view all. */
export function NotificationBell() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const [open, setOpen] = useState(false);
  const unread = useUnreadCount();
  const latest = useApiQuery<InboxPageDto>([...NTF_KEY, 'inbox', 'latest'], '/ntf/inbox?limit=8', { enabled: open });
  const openItem = useOpenNotification();
  const markAll = useMarkAllRead();
  const count = unread.data?.count ?? 0;
  const badge = badgeText(count);
  // The name must contain the visible badge text (WCAG 2.5.3), so "9+" gets its own wording.
  const label = !badge ? t('hdr.notifications') : count > 9 ? t('ntf.bellUnreadOver', { count, shown: badge }) : t('ntf.bellUnread', { count });

  return (
    <Popover open={open} onOpenChange={setOpen} className="!p-0 w-[360px] max-w-[92vw] overflow-hidden" label={t('hdr.notifications')}
      trigger={
        <IconButton header label={label} data-testid="ntf-bell">
          <Bell />{badge && <span className="dot" data-testid="ntf-badge" aria-hidden>{badge}</span>}
        </IconButton>
      }>
      <div className="flex items-center justify-between px-4 py-3 border-b border-[var(--border)]">
        <span className="font-semibold">{t('hdr.notifications')}</span>
        {count > 0 && <button type="button" className="text-xs c-brand font-semibold hover:underline" onClick={() => void markAll()} data-testid="ntf-mark-all">{t('hdr.markAll')}</button>}
      </div>
      <div className="max-h-[380px] overflow-y-auto" data-testid="ntf-dropdown">
        {latest.isPending ? (
          <div className="p-4 flex flex-col gap-4" role="status" aria-label={t('state.loading')}>
            {[0, 1, 2].map((i) => <div key={i} className="flex gap-3 items-center"><Skeleton className="w-8 h-8 rounded-lg" /><div className="flex-1 flex flex-col gap-1.5"><Skeleton className="h-3 w-4/5" /><Skeleton className="h-2.5 w-1/3" /></div></div>)}
          </div>
        ) : latest.error ? (
          <ScreenState kind="error" className="!py-6" onRetry={() => void latest.refetch()} traceId={latest.error.traceId} />
        ) : latest.data!.items.length === 0 ? (
          <ScreenState kind="success" className="!py-6" title={t('hdr.noNotifications')} description={t('ntf.emptyAllD')} />
        ) : (
          latest.data!.items.map((n) => <NotificationRow key={n.id} n={n} compact onOpen={(x) => { setOpen(false); void openItem(x); }} />)
        )}
      </div>
      <a href="/notifications" className="block text-center py-2.5 text-sm font-semibold c-brand hover:bg-[var(--surface-2)]" data-testid="ntf-view-all"
        onClick={(e) => { e.preventDefault(); setOpen(false); void navigate({ to: '/$page', params: { page: 'notifications' } }); }}>
        {t('ntf.viewAll')}
      </a>
    </Popover>
  );
}
