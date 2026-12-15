import { useEffect, useMemo, useRef, useState } from 'react';
import { useNavigate, useSearch } from '@tanstack/react-router';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { AlertTriangle, Bell, Bold, Download, Link2, List, Mail, Pilcrow, Search, Send } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { ApiError, api, useApiQuery } from '@epms/api-client';
import { Button, Callout, Card, Chip, Field, IconButton, Input, PillTabs, ScreenState, Select, TableSkeleton, Tabs, Textarea, toast, cn } from '@epms/ui';
import { useDebounced } from '../../lib/components';
import { download } from '../../adm/lib';
import { useApiErrorToast } from '../../iam/lib';
import { NTF_KEY } from '../components';
import { STATUS_TONE, absoluteTime, applyFormat, insertAt, unknownPlaceholders } from '../lib';
import { useSession } from '../../../lib/session';
import type { DeliveryLogDto, PreviewDto, TemplateDetailDto, TemplateListItemDto, TemplateText } from '../types';

type Tab = 'templates' | 'deliveries';

/** Notification templates and the delivery log (M07 §7.3–7.4): `?tab=deliveries`. */
export function TemplatesPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const search = useSearch({ strict: false }) as { tab?: string };
  const tab: Tab = search.tab === 'deliveries' ? 'deliveries' : 'templates';
  const go = (id: string) => void navigate({ to: '/$page', params: { page: 'templates' }, search: id === 'deliveries' ? { tab: id } : {}, replace: true });
  return (
    <div className="page">
      <div className="page-h"><div><h2 className="page-title">{t('nav.templates')}</h2><p className="page-sub">{t('ntf.tpl.sub')}</p></div></div>
      <div className="mb-4 [&_.tabs]:px-0">
        <Tabs label={t('nav.templates')} value={tab} onChange={go} items={[{ id: 'templates', label: t('ntf.tpl.tab') }, { id: 'deliveries', label: t('ntf.log.tab') }]} />
      </div>
      {tab === 'templates' ? <TemplatesTab /> : <DeliveryLogTab />}
    </div>
  );
}

const evName = (t: (k: string) => string, key: string) => t(`ntf.ev.${key}`);

function TemplatesTab() {
  const { t } = useTranslation();
  const list = useApiQuery<TemplateListItemDto[]>([...NTF_KEY, 'templates'], '/ntf/templates');
  const [q, setQ] = useState('');
  const [selected, setSelected] = useState<string | null>(null);
  const rows = useMemo(() => {
    const needle = q.trim().toLowerCase();
    return (list.data ?? []).filter((e) => !needle || e.eventKey.includes(needle) || evName(t, e.eventKey).toLowerCase().includes(needle));
  }, [list.data, q, t]);
  const current = selected ?? list.data?.[0]?.eventKey ?? null;

  return (
    <div className="grid grid-cols-1 xl:grid-cols-[1fr_440px] gap-4 items-start">
      <Card data-testid="tpl-events">
        <div className="px-4 py-3 border-b border-[var(--border)]">
          <div className="relative">
            <Search className="ic absolute top-1/2 -translate-y-1/2 start-3 muted pointer-events-none" aria-hidden />
            <Input type="search" value={q} onChange={(e) => setQ(e.target.value)} placeholder={t('ntf.tpl.search')} aria-label={t('ntf.tpl.search')} className="ps-9" data-testid="tpl-search" />
          </div>
        </div>
        {list.isPending ? <TableSkeleton rows={8} cols={4} /> : list.error ? <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /> : rows.length === 0 ? (
          <ScreenState kind="empty" title={t('ntf.tpl.noMatch')} description={t('ntf.tpl.noMatchD')} />
        ) : (
          <div className="tbl-wrap">
            <table className="tbl">
              <caption className="sr-only">{t('nav.templates')}</caption>
              <thead><tr>
                <th scope="col">{t('ntf.tpl.event')}</th>
                <th scope="col" className="hidden md:table-cell">{t('ntf.tpl.channels')}</th>
                <th scope="col">{t('ntf.tpl.languages')}</th>
                <th scope="col" className="hidden lg:table-cell">{t('ntf.tpl.delivery')}</th>
              </tr></thead>
              <tbody>
                {rows.map((e) => (
                  <tr key={e.eventKey} className={cn('cursor-pointer', current === e.eventKey && '!bg-[var(--brand-soft)]')} aria-selected={current === e.eventKey}
                    onClick={() => setSelected(e.eventKey)} data-event={e.eventKey}>
                    <td>
                      <button type="button" className="text-start w-full outline-none focus-visible:underline" onClick={() => setSelected(e.eventKey)} aria-pressed={current === e.eventKey}>
                        <span className="strong block">{evName(t, e.eventKey)}</span>
                        <span className="block text-[11.5px] muted font-mono" dir="ltr">{e.eventKey}</span>
                      </button>
                    </td>
                    <td className="hidden md:table-cell">
                      <div className="flex gap-1">{e.channels.map((c) => <span key={c} className="tag" title={t(`ntf.ch.${c}`)}>{c === 'email' ? <Mail className="ic" aria-hidden /> : <Bell className="ic" aria-hidden />}<span className="sr-only">{t(`ntf.ch.${c}`)}</span></span>)}</div>
                    </td>
                    <td><Chip tone="green" dot={false}>{'EN · ع'}</Chip></td>
                    <td className="hidden lg:table-cell">
                      {e.deliveryRate === null ? <span className="text-[12px] muted">{t('ntf.tpl.noSends')}</span> : (
                        <div className="flex items-center gap-2" title={t('ntf.tpl.sent30', { count: e.sent30d })}>
                          <div className="bar thin w-16" aria-hidden><span className={e.deliveryRate >= 95 ? 'bg-success' : 'bg-warning'} style={{ width: `${e.deliveryRate}%` }} /></div>
                          <span className="text-[12px] num">{`${e.deliveryRate}%`}</span>
                        </div>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Card>
      {current && <TemplateEditor key={current} eventKey={current} />}
    </div>
  );
}

type FieldKey = 'subject' | 'body';

function TemplateEditor({ eventKey }: { eventKey: string }) {
  const { t, i18n } = useTranslation();
  const qc = useQueryClient();
  const errToast = useApiErrorToast();
  const detail = useApiQuery<TemplateDetailDto>([...NTF_KEY, 'template', eventKey], `/ntf/templates/${eventKey}/email`);
  const [lang, setLang] = useState<'en' | 'ar'>(i18n.language === 'ar' ? 'ar' : 'en');
  const [draft, setDraft] = useState<TemplateText | null>(null);
  const [serverError, setServerError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const [testing, setTesting] = useState(false);
  const subjectRef = useRef<HTMLInputElement>(null);
  const bodyRef = useRef<HTMLTextAreaElement>(null);
  const lastFocus = useRef<FieldKey>('body');

  useEffect(() => { if (detail.data) setDraft({ subjectEn: detail.data.subjectEn, subjectAr: detail.data.subjectAr, bodyEn: detail.data.bodyEn, bodyAr: detail.data.bodyAr }); }, [detail.data]);

  const debounced = useDebounced(draft, 300);
  // Live preview: the server renders the draft with sample data in the edited language (same renderer as real sends).
  const preview = useQuery<PreviewDto, ApiError>({
    queryKey: [...NTF_KEY, 'preview', eventKey, lang, debounced],
    enabled: !!debounced,
    queryFn: () => api.post<PreviewDto>(`/ntf/templates/${eventKey}/email/preview`, { lang, ...debounced }),
    placeholderData: (prev) => prev,
  });

  if (detail.isPending || !draft) {
    return <Card className="xl:sticky xl:top-20">{detail.error ? <ScreenState kind="error" traceId={detail.error.traceId} onRetry={() => void detail.refetch()} /> : <TableSkeleton rows={6} cols={1} />}</Card>;
  }
  const d = detail.data!;
  const subjectKey = lang === 'ar' ? 'subjectAr' : 'subjectEn';
  const bodyKey = lang === 'ar' ? 'bodyAr' : 'bodyEn';
  const unknown = unknownPlaceholders([draft.subjectEn, draft.subjectAr, draft.bodyEn, draft.bodyAr], d.placeholders);
  const missing = !draft.subjectEn.trim() || !draft.subjectAr.trim() || !draft.bodyEn.trim() || !draft.bodyAr.trim();
  const dirty = draft.subjectEn !== d.subjectEn || draft.subjectAr !== d.subjectAr || draft.bodyEn !== d.bodyEn || draft.bodyAr !== d.bodyAr;
  const dir = lang === 'ar' ? 'rtl' : 'ltr';

  const set = (key: keyof TemplateText, value: string) => { setServerError(null); setDraft((x) => x && { ...x, [key]: value }); };
  const insertPlaceholder = (p: string) => {
    const token = `{{${p}}}`;
    const field = lastFocus.current;
    const el = field === 'subject' ? subjectRef.current : bodyRef.current;
    const key = field === 'subject' ? subjectKey : bodyKey;
    const value = draft[key];
    const { value: next, caret } = insertAt(value, el?.selectionStart ?? value.length, el?.selectionEnd ?? value.length, token);
    set(key, next);
    requestAnimationFrame(() => { el?.focus(); el?.setSelectionRange(caret, caret); });
  };
  const format = (kind: 'bold' | 'link' | 'list' | 'paragraph') => {
    const el = bodyRef.current;
    const value = draft[bodyKey];
    const { value: next, caret } = applyFormat(value, el?.selectionStart ?? value.length, el?.selectionEnd ?? value.length, kind);
    set(bodyKey, next);
    requestAnimationFrame(() => { el?.focus(); el?.setSelectionRange(caret, caret); });
  };

  const save = async () => {
    setSaving(true);
    try {
      const res = await api.put<TemplateDetailDto>(`/ntf/templates/${eventKey}/email`, draft);
      qc.setQueryData([...NTF_KEY, 'template', eventKey], res.data);
      toast.success(t('toast.saved'));
    } catch (e) {
      if (e instanceof ApiError && (e.code === 'unknown_placeholder' || e.code === 'both_languages_required')) setServerError(e.message);
      else errToast(e);
    } finally { setSaving(false); }
  };
  // The test e-mail uses the saved text: never while a save is still on its way (FS-M07-3).
  const sendTest = async () => {
    if (saving) return;
    setTesting(true);
    try {
      await api.post(`/ntf/templates/${eventKey}/email/test?lang=${lang}`);
      toast.info(t('ntf.tpl.testSent'));
    } catch (e) { errToast(e); } finally { setTesting(false); }
  };

  return (
    <Card className="h-fit xl:sticky xl:top-20 xl:max-h-[calc(100vh-6rem)] xl:overflow-y-auto" data-testid="tpl-editor">
      <div className="card-h">
        <span className="tile t-navy" aria-hidden><Mail className="ic" /></span>
        <div className="flex-1 min-w-0">
          <h3 className="card-title">{evName(t, eventKey)}</h3>
          <p className="card-sub">{d.isDefault ? t('ntf.tpl.editDDefault') : t('ntf.tpl.editDVersion', { version: d.version, name: d.updatedByName ?? '' })}</p>
        </div>
        <PillTabs label={t('ntf.tpl.editLang')} value={lang} onChange={(v) => setLang(v as 'en' | 'ar')}
          items={[{ id: 'en', label: 'EN', testId: 'tpl-lang-en' }, { id: 'ar', label: 'ع', testId: 'tpl-lang-ar' }]} />
      </div>
      <div className="card-b flex flex-col gap-3">
        <Field label={t('ntf.tpl.subject')} error={!draft[subjectKey].trim() ? t('ntf.tpl.bothRequired') : undefined}>
          {(id, describedBy) => (
            <Input ref={subjectRef} id={id} aria-describedby={describedBy} dir={dir} lang={lang} value={draft[subjectKey]} invalid={!draft[subjectKey].trim()}
              onFocus={() => { lastFocus.current = 'subject'; }} onChange={(e) => set(subjectKey, e.target.value)} data-testid="tpl-subject" />
          )}
        </Field>
        <div>
          <div className="text-[12px] muted mb-1.5" id="ph-label">{t('ntf.tpl.placeholders')}</div>
          <div className="flex flex-wrap gap-1.5" role="group" aria-labelledby="ph-label">
            {d.placeholders.map((p) => (
              <button key={p} type="button" className="tag font-mono !text-[11px] hover:!bg-[var(--brand-soft)]" dir="ltr" onMouseDown={(e) => e.preventDefault()}
                onClick={() => insertPlaceholder(p)} data-placeholder={p}>{`{{${p}}}`}</button>
            ))}
          </div>
        </div>
        <Field label={t('ntf.tpl.body')} error={!draft[bodyKey].trim() ? t('ntf.tpl.bothRequired') : undefined}>
          {(id, describedBy) => (
            <div className="rounded-xl border border-[var(--border-strong)] overflow-hidden focus-within:ring-2 focus-within:ring-[var(--brand)]">
              <div className="flex gap-1 px-2 py-1.5 border-b border-[var(--border)] bg-[var(--surface-2)]" role="toolbar" aria-label={t('ntf.tpl.format')}>
                <IconButton label={t('ntf.tpl.bold')} onMouseDown={(e) => e.preventDefault()} onClick={() => format('bold')}><Bold /></IconButton>
                <IconButton label={t('ntf.tpl.link')} onMouseDown={(e) => e.preventDefault()} onClick={() => format('link')}><Link2 /></IconButton>
                <IconButton label={t('ntf.tpl.list')} onMouseDown={(e) => e.preventDefault()} onClick={() => format('list')}><List /></IconButton>
                <IconButton label={t('ntf.tpl.paragraph')} onMouseDown={(e) => e.preventDefault()} onClick={() => format('paragraph')}><Pilcrow className="flip-rtl" /></IconButton>
              </div>
              <Textarea ref={bodyRef} id={id} aria-describedby={describedBy} dir={dir} lang={lang} rows={6} value={draft[bodyKey]}
                className="!border-0 !rounded-none !ring-0 !text-[13px]" onFocus={() => { lastFocus.current = 'body'; }}
                onChange={(e) => set(bodyKey, e.target.value)} data-testid="tpl-body" />
            </div>
          )}
        </Field>
        {unknown.length > 0 && (
          <Callout icon={<AlertTriangle />} className="callout-warning"><span role="alert" data-testid="tpl-unknown">{t('ntf.tpl.unknown', { list: unknown.map((p) => `{{${p}}}`).join(', ') })}</span></Callout>
        )}
        {serverError && unknown.length === 0 && <Callout icon={<AlertTriangle />} className="callout-warning"><span role="alert">{serverError}</span></Callout>}
        <div>
          <div className="text-[12px] muted mb-1.5">{t('ntf.tpl.preview')}</div>
          <div className="rounded-2xl border border-[var(--border)] overflow-hidden bg-[#F4F6F8]" data-testid="tpl-preview">
            {preview.data ? (
              <>
                <div className="px-3 py-2 text-[12px] border-b border-[var(--border)] bg-[var(--surface)] truncate">
                  <span className="muted">{t('ntf.tpl.subject')}{': '}</span><bdi className="font-semibold" dir={preview.data.dir} lang={preview.data.lang} data-testid="tpl-preview-subject">{preview.data.subject}</bdi>
                </div>
                <iframe title={t('ntf.tpl.preview')} srcDoc={preview.data.html} sandbox="" className="w-full h-[360px] bg-white block" />
              </>
            ) : preview.error ? <ScreenState kind="error" className="!py-6" onRetry={() => void preview.refetch()} /> : <div className="h-[360px] skel" />}
          </div>
        </div>
      </div>
      <div className="sticky-bar">
        <Button variant="ghost" icon={<Send className="flip-rtl" />} loading={testing} disabled={saving} onClick={() => void sendTest()} data-testid="tpl-test">{t('ntf.tpl.sendTest')}</Button>
        <Button variant="primary" loading={saving} disabled={!dirty || unknown.length > 0 || missing} onClick={() => void save()} data-testid="tpl-save">{t('common.save')}</Button>
      </div>
    </Card>
  );
}

const STATUSES = ['sent', 'delivered', 'bounced', 'failed', 'queued', 'suppressed'] as const;

function DeliveryLogTab() {
  const { t, i18n } = useTranslation();
  const { me } = useSession();
  const errToast = useApiErrorToast();
  const events = useApiQuery<TemplateListItemDto[]>([...NTF_KEY, 'templates'], '/ntf/templates', { retry: false });
  const [status, setStatus] = useState('');
  const [event, setEvent] = useState('');
  const [channel, setChannel] = useState('');
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const qs = new URLSearchParams();
  if (status) qs.set('status', status);
  if (event) qs.set('event', event);
  if (channel) qs.set('channel', channel);
  if (from) qs.set('from', new Date(`${from}T00:00:00`).toISOString());
  if (to) qs.set('to', new Date(`${to}T23:59:59`).toISOString());
  const query = qs.toString();
  const log = useApiQuery<DeliveryLogDto>([...NTF_KEY, 'deliveries', query], `/ntf/deliveries${query ? `?${query}` : ''}`);
  const lang = i18n.language;
  const active = [status, event, channel, from, to].filter(Boolean).length;

  const exportCsv = async () => {
    try { await download(`/ntf/deliveries?format=csv${query ? `&${query}` : ''}`, 'deliveries.csv'); } catch (e) { errToast(e); }
  };

  return (
    <div className="flex flex-col gap-4">
      {log.data?.bounceAlert && (
        <Callout icon={<AlertTriangle />} className="callout-warning">
          <span role="status" data-testid="bounce-banner">{t('ntf.log.bounceBanner', { rate: (Math.round(log.data.bounceRate7d * 10) / 10).toLocaleString(lang === 'ar' ? 'ar-u-nu-latn' : 'en') })}</span>
        </Callout>
      )}
      <Card data-testid="delivery-log">
        <div className="flex flex-wrap items-end gap-2 px-4 py-3 border-b border-[var(--border)]">
          <Select className="input-sm !w-auto" aria-label={t('ntf.log.status')} value={status} onChange={(e) => setStatus(e.target.value)} data-testid="log-status"
            options={[{ value: '', label: t('ntf.log.allStatuses') }, ...STATUSES.map((s) => ({ value: s, label: t(`ntf.st.${s}`) }))]} />
          <Select className="input-sm !w-auto max-w-[220px]" aria-label={t('ntf.tpl.event')} value={event} onChange={(e) => setEvent(e.target.value)} data-testid="log-event"
            options={[{ value: '', label: t('ntf.log.allEvents') }, ...(events.data ?? []).map((e) => ({ value: e.eventKey, label: evName(t, e.eventKey) }))]} />
          <Select className="input-sm !w-auto" aria-label={t('ntf.log.channel')} value={channel} onChange={(e) => setChannel(e.target.value)}
            options={[{ value: '', label: t('ntf.log.allChannels') }, { value: 'email', label: t('ntf.ch.email') }]} />
          <label className="flex items-center gap-1.5 text-[12px] muted">{t('ntf.log.from')}<Input type="date" inputSize="sm" className="!w-auto" value={from} max={to || undefined} onChange={(e) => setFrom(e.target.value)} /></label>
          <label className="flex items-center gap-1.5 text-[12px] muted">{t('ntf.log.to')}<Input type="date" inputSize="sm" className="!w-auto" value={to} min={from || undefined} onChange={(e) => setTo(e.target.value)} /></label>
          {active > 0 && <Button size="sm" variant="ghost" onClick={() => { setStatus(''); setEvent(''); setChannel(''); setFrom(''); setTo(''); }}>{t('ntf.log.clear')}</Button>}
          <div className="flex-1" />
          <Button size="sm" variant="secondary" icon={<Download />} onClick={() => void exportCsv()} data-testid="log-csv">{t('ntf.log.csv')}</Button>
        </div>
        {log.isPending ? <TableSkeleton rows={8} cols={6} /> : log.error ? <ScreenState kind="error" traceId={log.error.traceId} onRetry={() => void log.refetch()} /> : log.data!.items.length === 0 ? (
          <ScreenState kind="empty" title={t('ntf.log.empty')} description={t(active ? 'ntf.log.emptyFiltered' : 'ntf.log.emptyD')} />
        ) : (
          <div className="tbl-wrap">
            <table className="tbl">
              <caption className="sr-only">{t('ntf.log.tab')}</caption>
              <thead><tr>
                <th scope="col">{t('ntf.log.time')}</th><th scope="col">{t('ntf.tpl.event')}</th><th scope="col">{t('ntf.log.recipient')}</th>
                <th scope="col" className="hidden md:table-cell">{t('ntf.log.channel')}</th><th scope="col" className="hidden md:table-cell">{t('ntf.log.language')}</th>
                <th scope="col">{t('ntf.log.status')}</th><th scope="col" className="hidden lg:table-cell">{t('ntf.log.error')}</th>
              </tr></thead>
              <tbody>
                {log.data!.items.map((r) => (
                  <tr key={r.id} data-status={r.status}>
                    <td className="whitespace-nowrap text-[12.5px]"><time dateTime={r.createdAt}>{absoluteTime(r.createdAt, lang, me?.tenant.timeZone)}</time></td>
                    <td><div className="text-[13px]">{evName(t, r.eventKey)}</div><div className="text-[11px] muted font-mono" dir="ltr">{r.eventKey}</div></td>
                    <td><div className="text-[13px] font-semibold">{r.recipientName}</div><div className="text-[11.5px] muted" dir="ltr">{r.recipientEmail}</div></td>
                    <td className="hidden md:table-cell text-[12.5px]">{t(`ntf.ch.${r.channel}`)}</td>
                    <td className="hidden md:table-cell text-[12.5px]">{t(`ntf.lang.${r.language === 'ar' ? 'ar' : 'en'}`)}</td>
                    <td><Chip tone={STATUS_TONE[r.status] ?? 'grey'}>{t(`ntf.st.${r.status}`)}</Chip></td>
                    <td className="hidden lg:table-cell text-[12px] muted max-w-[260px] truncate" title={r.error ?? undefined}>{r.error ?? '—'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
            <div className="px-4 py-2.5 text-[12px] muted border-t border-[var(--border)]">{t('ntf.log.showing', { shown: log.data!.items.length, total: log.data!.total })}</div>
          </div>
        )}
      </Card>
    </div>
  );
}
