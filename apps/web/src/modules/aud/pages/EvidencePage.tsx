import { useEffect, useMemo, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import {
  BadgeCheck, Building2, FileArchive, FileLock2, FileText, FileWarning, Files, GitBranch, Grid3x3, History, Landmark, Loader, Megaphone, PackagePlus, RotateCcw,
  ScrollText, Stamp, User, X,
} from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { perm } from '@epms/permissions';
import { api, useApiQuery } from '@epms/api-client';
import { Button, Card, CardHeader, Chip, DropdownMenu, Field, IconButton, Input, PillTabs, RadioCards, ScreenState, Select, TableSkeleton, toast } from '@epms/ui';
import { Page } from '../../../pages/system';
import { useSession } from '../../../lib/session';
import { useApiErrorToast } from '../../iam/lib';
import { AUD_KEY, CONTENTS, fmtBytes } from '../lib';
import type { Content, Pack, Preset, ScopeType } from '../types';

const CONTENT_ICON: Record<Content, React.ReactNode> = {
  versions: <GitBranch />, approvals: <Stamp />, attestations: <BadgeCheck />, exceptions: <FileWarning />, mappings: <Grid3x3 />, audit_extract: <ScrollText />,
};

const today = () => new Date().toISOString().slice(0, 10);
const ytd = () => `${new Date().getFullYear()}-01-01`;

/** Evidence packs (M18 §7.2): build card (scope, period, contents, language, presets) and the 90-day export history. */
export function EvidencePage() {
  const { t, i18n } = useTranslation();
  const qc = useQueryClient();
  const { can } = useSession();
  const onError = useApiErrorToast();
  const canAudit = can(perm('audit.view', 'all'));
  const [scope, setScope] = useState<ScopeType>('framework');
  const [more, setMore] = useState(false);
  const [refs, setRefs] = useState<string[]>([]);
  const [docInput, setDocInput] = useState('');
  const [from, setFrom] = useState(ytd());
  const [to, setTo] = useState(today());
  const [contents, setContents] = useState<Content[]>(['versions', 'approvals', 'attestations', 'exceptions', 'mappings']);
  const [language, setLanguage] = useState<'en' | 'ar' | 'both'>(i18n.language === 'ar' ? 'ar' : 'en');
  const [preset, setPreset] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const frameworks = useApiQuery<{ items: { id: string; short: string; nameEn: string | null; nameAr: string | null; active?: boolean }[] }>(
    [...AUD_KEY, 'frameworks'], '/frameworks', { enabled: scope === 'framework' || scope === 'control' });
  const campaigns = useApiQuery<{ items: { id: string; nameEn: string; nameAr: string | null }[] } | { id: string; nameEn: string; nameAr: string | null }[]>(
    [...AUD_KEY, 'campaigns'], '/att/campaigns', { enabled: scope === 'campaign' });
  const units = useApiQuery<{ code: string; en: string; ar: string }[] | { items: { code: string; en: string; ar: string }[] }>(
    [...AUD_KEY, 'units'], '/iam/org-units', { enabled: scope === 'org_unit' });
  const presets = useApiQuery<{ items: Preset[] }>([...AUD_KEY, 'presets'], '/evidence/presets');
  const history = useApiQuery<{ items: Pack[] }>([...AUD_KEY, 'packs'], '/evidence/packs', {
    refetchInterval: (q) => (q.state.data?.items.some((p) => p.status === 'queued' || p.status === 'running') ? 2500 : false),
  });

  // A pack finishing while the page is open: toast once.
  const [seenRunning, setSeenRunning] = useState<Set<string>>(new Set());
  useEffect(() => {
    const items = history.data?.items ?? [];
    const running = new Set(items.filter((p) => p.mine && (p.status === 'queued' || p.status === 'running')).map((p) => p.id));
    for (const id of seenRunning) {
      const p = items.find((x) => x.id === id);
      if (p?.status === 'done') toast.success(t('aud.ev.ready', { name: p.name }));
      if (p?.status === 'failed') toast.error(t('aud.ev.failedToast', { name: p.name }));
    }
    if ([...running].join() !== [...seenRunning].join()) setSeenRunning(running);
  }, [history.data, seenRunning, t]);

  const ar = i18n.language === 'ar';
  const list = <T,>(d: T[] | { items: T[] } | undefined): T[] => (Array.isArray(d) ? d : d?.items ?? []);
  const scopeOptions = [
    { value: 'documents', title: t('aud.ev.scope.documents'), icon: <Files /> },
    { value: 'framework', title: t('aud.ev.scope.framework'), icon: <Landmark /> },
    { value: 'campaign', title: t('aud.ev.scope.campaign'), icon: <Megaphone /> },
    ...(more ? [{ value: 'org_unit', title: t('aud.ev.scope.org_unit'), icon: <Building2 /> }, { value: 'user', title: t('aud.ev.scope.user'), icon: <User /> }] : []),
  ];
  const pickScope = (s: string) => { setScope(s as ScopeType); setRefs([]); };
  const applyPreset = (p: Preset) => {
    setPreset(p.key); setScope(p.scopeType); setRefs([]); setContents(p.contents.filter((c) => c !== 'audit_extract' || canAudit));
    if (p.scopeType === 'org_unit' || p.scopeType === 'user') setMore(true);
  };
  const addDoc = () => {
    const v = docInput.trim().toUpperCase();
    if (v && !refs.includes(v)) setRefs([...refs, v]);
    setDocInput('');
  };
  const toggle = (c: Content) => setContents(contents.includes(c) ? contents.filter((x) => x !== c) : [...contents, c]);

  const generate = async () => {
    if (refs.length === 0) { toast.error(t('aud.ev.scopeReq')); return; }
    if (contents.length === 0) { toast.error(t('aud.ev.contentsReq')); return; }
    setBusy(true);
    try {
      await api.post('/evidence/packs', { scopeType: scope, scopeRefs: refs, from, to, contents, language, preset });
      toast.info(t('aud.ev.queued'));
      await qc.invalidateQueries({ queryKey: [...AUD_KEY, 'packs'] });
    } catch (e) { onError(e); } finally { setBusy(false); }
  };

  const retry = async (p: Pack) => {
    try { await api.post(`/evidence/packs/${p.id}/retry`, {}); await qc.invalidateQueries({ queryKey: [...AUD_KEY, 'packs'] }); } catch (e) { onError(e); }
  };

  const running = (history.data?.items ?? []).some((p) => p.mine && (p.status === 'queued' || p.status === 'running'));

  return (
    <Page title={t('nav.evidence')} subtitle={t('aud.ev.sub')}>
      <div className="grid gap-4 lg:grid-cols-[1fr_400px]">
        <Card>
          <CardHeader title={t('aud.ev.build')} subtitle={t('aud.ev.buildSub')} icon={<PackagePlus />} tone="t-gold"
            actions={(presets.data?.items.length ?? 0) > 0 && (
              <DropdownMenu trigger={<Button size="sm" variant="secondary" data-testid="ev-presets">{t('aud.ev.presets')}</Button>}
                sections={[{ items: presets.data!.items.map((p) => ({ id: p.key, label: t(`aud.ev.preset.${p.key}`), onSelect: () => applyPreset(p) })) }]} />
            )} />
          <div className="card-b grid gap-4">
            <div>
              <div className="font-semibold text-[13px] mb-2">{t('aud.ev.scope')}</div>
              <RadioCards name="ev-scope" value={scope} onChange={pickScope} options={scopeOptions} label={t('aud.ev.scope')} columns={3} />
              <Button size="sm" variant="ghost" className="mt-2" onClick={() => setMore(!more)} aria-expanded={more}>{more ? t('aud.ev.less') : t('aud.ev.more')}</Button>
            </div>
            {scope === 'documents' && (
              <Field label={t('aud.ev.documents')}>{(id, d) => <>
                <div className="flex flex-wrap gap-1 mb-2">{refs.map((r) => (
                  <Chip key={r} tone="grey" dot={false}><bdi dir="ltr">{r}</bdi>
                    <IconButton label={t('aud.ev.remove', { code: r })} onClick={() => setRefs(refs.filter((x) => x !== r))}><X /></IconButton></Chip>
                ))}</div>
                <Input id={id} aria-describedby={d} value={docInput} onChange={(e) => setDocInput(e.target.value)} placeholder={t('aud.ev.docHint')} dir="ltr" data-testid="ev-doc-input"
                  onKeyDown={(e) => { if (e.key === 'Enter' || e.key === ',') { e.preventDefault(); addDoc(); } }} onBlur={addDoc} />
              </>}</Field>
            )}
            {scope === 'framework' && (
              <Field label={t('aud.ev.framework')}>{(id, d) => <>
                <Select id={id} aria-describedby={d} value={refs[0] ?? ''} onChange={(e) => setRefs(e.target.value ? [e.target.value] : [])} data-testid="ev-framework"
                  options={[{ value: '', label: t('aud.ev.pick') }, ...list(frameworks.data).filter((f) => f.active !== false)
                    .map((f) => ({ value: f.id, label: `${f.short} · ${(ar ? f.nameAr ?? f.nameEn : f.nameEn ?? f.nameAr) ?? ''}` }))]} />
              </>}</Field>
            )}
            {scope === 'campaign' && (
              <Field label={t('aud.ev.campaign')}>{(id, d) => <>
                <Select id={id} aria-describedby={d} value={refs[0] ?? ''} onChange={(e) => setRefs(e.target.value ? [e.target.value] : [])} data-testid="ev-campaign"
                  options={[{ value: '', label: t('aud.ev.pick') }, ...list(campaigns.data).map((c) => ({ value: c.id, label: ar ? c.nameAr ?? c.nameEn : c.nameEn }))]} />
              </>}</Field>
            )}
            {scope === 'org_unit' && (
              <Field label={t('aud.ev.unit')}>{(id, d) => <>
                <Select id={id} aria-describedby={d} value={refs[0] ?? ''} onChange={(e) => setRefs(e.target.value ? [e.target.value] : [])}
                  options={[{ value: '', label: t('aud.ev.pick') }, ...list(units.data).map((u) => ({ value: u.code, label: `${u.code} · ${ar ? u.ar : u.en}` }))]} />
              </>}</Field>
            )}
            {scope === 'user' && (
              <Field label={t('aud.ev.person')} help={t('aud.ev.personHelp')}>{(id, d) => <>
                <Input id={id} aria-describedby={d} value={refs[0] ?? ''} onChange={(e) => setRefs(e.target.value.trim() ? [e.target.value.trim()] : [])} dir="ltr" />
              </>}</Field>
            )}
            <div className="grid gap-3 sm:grid-cols-2">
              <Field label={t('aud.f.from')}>{(id, d) => <><Input id={id} aria-describedby={d} type="date" value={from} onChange={(e) => setFrom(e.target.value)} data-testid="ev-from" /></>}</Field>
              <Field label={t('aud.f.to')}>{(id, d) => <><Input id={id} aria-describedby={d} type="date" value={to} onChange={(e) => setTo(e.target.value)} data-testid="ev-to" /></>}</Field>
            </div>
            <div>
              <div className="font-semibold text-[13px] mb-2">{t('aud.ev.contents')}</div>
              <div className="grid gap-2 sm:grid-cols-2">
                {CONTENTS.filter((c) => c !== 'audit_extract' || canAudit).map((c) => (
                  <label key={c} className={`option-card flex gap-3 items-center ${contents.includes(c) ? 'on' : ''}`}>
                    <input type="checkbox" className="check" checked={contents.includes(c)} onChange={() => toggle(c)} data-testid={`ev-c-${c}`} />
                    <span className="tile sm t-navy" aria-hidden><span className="ic">{CONTENT_ICON[c]}</span></span>
                    <span className="text-[13.5px] font-medium">{t(`aud.ev.c.${c}`)}</span>
                  </label>
                ))}
              </div>
            </div>
            <Field label={t('aud.ev.language')}>{() => <>
              <PillTabs label={t('aud.ev.language')} value={language} onChange={(v) => setLanguage(v as 'en' | 'ar' | 'both')}
                items={[{ id: 'en', label: t('aud.ev.lang.en') }, { id: 'ar', label: t('aud.ev.lang.ar') }, { id: 'both', label: t('aud.ev.lang.both') }]} />
            </>}</Field>
            <div className="rounded-lg p-3 flex gap-2 items-start text-[12.5px]" style={{ background: 'var(--surface-2)' }}>
              <FileLock2 className="ic shrink-0" aria-hidden />{t('aud.ev.output')}
            </div>
          </div>
          <div className="card-b sticky bottom-0 flex items-center justify-between gap-3 border-t border-[var(--line)]" style={{ background: 'var(--surface)' }}>
            <span className="muted text-[12.5px]">{t('aud.ev.audited')}</span>
            <Button variant="primary" loading={busy} disabled={busy || running} onClick={() => void generate()} data-testid="ev-generate">
              {running ? <><Loader className="ic animate-pulse" aria-hidden />{t('aud.ev.generating')}</> : t('aud.ev.generate')}
            </Button>
          </div>
        </Card>
        <HistoryCard state={history} onRetry={(p) => void retry(p)} />
      </div>
    </Page>
  );
}

function HistoryCard({ state, onRetry }: { state: ReturnType<typeof useApiQuery<{ items: Pack[] }>>; onRetry: (p: Pack) => void }) {
  const { t, i18n } = useTranslation();
  const loc = i18n.language === 'ar' ? 'ar-u-nu-latn' : 'en';
  const df = useMemo(() => new Intl.DateTimeFormat(loc, { dateStyle: 'medium' }), [loc]);
  const items = state.data?.items ?? [];
  return (
    <Card>
      <CardHeader title={t('aud.ev.history')} subtitle={t('aud.ev.historySub')} icon={<History />} />
      {state.isPending ? <div className="card-b"><TableSkeleton rows={4} cols={2} /></div>
        : state.error ? <ScreenState kind={state.error.status === 403 ? 'forbidden' : 'error'} onRetry={() => void state.refetch()} />
        : items.length === 0 ? <ScreenState kind="empty" title={t('aud.ev.historyEmpty')} />
        : (
          <ul className="card-b grid gap-3" data-testid="ev-history">
            {items.map((p) => {
              const tone = p.status === 'done' ? 't-green' : p.status === 'failed' ? 't-red' : p.status === 'expired' ? 't-slate' : 't-amber';
              return (
                <li key={p.id} className="flex gap-3 items-start" data-testid="ev-row" data-status={p.status}>
                  <span className={`tile sm ${tone}`} aria-hidden><span className="ic">{p.status === 'done' ? <FileArchive /> : p.status === 'failed' ? <FileWarning /> : p.status === 'expired' ? <FileText /> : <Loader className="animate-pulse" />}</span></span>
                  <div className="min-w-0 flex-1">
                    <div className="font-semibold text-[13.5px] truncate"><bdi>{p.name}</bdi></div>
                    <div className="muted text-[12px]">{[p.requestedBy?.name, df.format(new Date(p.createdAt)), p.sizeBytes ? fmtBytes(p.sizeBytes, loc) : null].filter(Boolean).join(' · ')}</div>
                    {p.status === 'failed' && <div className="text-[12px] mt-1" style={{ color: 'var(--danger)' }}>{t('aud.ev.failed')} — {t(`aud.ev.err.${p.error?.split(':')[0] ?? 'unknown'}`, { defaultValue: p.error ?? '' })}
                      {p.error?.includes(':') && <> ({t(`aud.ev.c.${p.error.split(':')[1]}`, { defaultValue: p.error.split(':')[1] })})</>}</div>}
                  </div>
                  <div className="flex gap-1 items-center shrink-0">
                    {(p.status === 'queued' || p.status === 'running') && <Chip tone="amber">{t('aud.ev.running')} {p.progress}%</Chip>}
                    {p.status === 'expired' && <Chip tone="grey">{t('aud.ev.expired')}</Chip>}
                    {p.status === 'done' && p.pdfUrl && <a className="btn btn-secondary btn-sm" href={p.pdfUrl} aria-label={t('aud.ev.pdf', { name: p.name })} data-testid="ev-pdf">PDF</a>}
                    {p.status === 'done' && p.zipUrl && <a className="btn btn-secondary btn-sm" href={p.zipUrl} aria-label={t('aud.ev.zip', { name: p.name })} data-testid="ev-zip">ZIP</a>}
                    {p.status === 'failed' && p.mine && <Button size="sm" variant="ghost" onClick={() => onRetry(p)} data-testid="ev-retry"><RotateCcw className="ic" aria-hidden />{t('aud.ev.retry')}</Button>}
                  </div>
                </li>
              );
            })}
          </ul>
        )}
    </Card>
  );
}
