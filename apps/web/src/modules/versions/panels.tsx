import { useEffect, useMemo, useState } from 'react';
import { Link } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { GitCompare, Lock, Save } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Button, Checkbox, Chip, Field, RadioCards, ScreenState, Skeleton, Textarea, toast } from '@epms/ui';
import { useApiErrorToast } from '../iam/lib';
import type { DocumentDetail } from '../lib/types';
import { DRAFT_SAVED_EVENT, type EditorPanelProps } from '../authoring/slots';
import { VersionTimeline } from './components';
import { useCompare, useVersions } from './lib';
import type { ChangeClass, ChangeInfoBody, VersionItem } from './types';

/** Document page "Versions" tab (M05 §7.2): the visible history and a link to the full compare screen. */
export function DocumentVersionsTab({ detail }: { detail: DocumentDetail }) {
  const { t } = useTranslation();
  const list = useVersions(detail.document.id);
  if (list.isPending) return <div className="card-b flex flex-col gap-3" data-testid="versions-tab-loading">{[0, 1, 2].map((i) => <Skeleton key={i} className="h-12 w-full" />)}</div>;
  if (list.error) return <div className="card-b"><ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /></div>;
  const items = list.data.items;
  if (items.length === 0) return <div className="card-b"><ScreenState kind="empty" title={t('ver.empty')} /></div>;
  return (
    <div className="card-b" data-testid="versions-tab">
      {items.length > 1 && (
        <div className="flex justify-end mb-3">
          <Link to="/documents/$code/versions" params={{ code: detail.document.code }} className="btn btn-secondary btn-sm" data-testid="compare-link">
            <GitCompare className="ic" aria-hidden />{t('ver.compareLink')}
          </Link>
        </div>
      )}
      <VersionTimeline items={items} />
    </div>
  );
}

/** The number a submitted version would get (mirrors VersionNumbering on the server). */
export function nextNumber(changeClass: ChangeClass, basedOn: string | null): string | null {
  const m = basedOn ? /^v?(\d+)(?:\.(\d+))?/i.exec(basedOn.trim()) : null;
  if (!m) return changeClass === 'major' ? '1.0' : null;
  const major = Number(m[1]); const minor = Number(m[2] ?? 0);
  return changeClass === 'major' ? `${major + 1}.0` : `${major}.${minor + 1}`;
}

const MAX = 2000;
const STORE_DELAY_MS = 3000;

/** Editor side panel "Change information" (M05 §7.4, VER-02/VER-07): class, bilingual summary and reader-facing note. */
export function ChangeInfoPanel({ view }: EditorPanelProps) {
  const { t } = useTranslation();
  const id = view.version.id;
  const q = useApiQuery<VersionItem>(['ver', 'version', id], `/ver/versions/${id}`, { retry: (n, e) => e.status !== 404 && n < 2 });
  if (q.isPending) return <div className="p-4 flex flex-col gap-3">{[0, 1, 2].map((i) => <Skeleton key={i} className="h-10 w-full" />)}</div>;
  if (q.error) return <div className="p-4"><ScreenState kind="error" traceId={q.error.traceId} onRetry={() => void q.refetch()} /></div>;
  return <ChangeInfoForm key={`${q.data.version.id}:${q.data.version.version}`} item={q.data} title={t('ver.ci.title')} />;
}

function ChangeInfoForm({ item, title }: { item: VersionItem; title: string }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const v = item.version;
  const locked = v.status !== 'draft' || !item.canEditChangeInfo;
  const first = !v.basedOnLabel;
  const [form, setForm] = useState<ChangeInfoBody>({
    changeClass: v.changeClass ?? (first ? 'major' : null), summaryEn: v.changeSummaryEn, summaryAr: v.changeSummaryAr,
    whatChangedEn: v.whatChangedEn, whatChangedAr: v.whatChangedAr, whatChangedAiInteractionId: null, whatChangedConfirmed: v.whatChangedConfirmed,
  });
  const [busy, setBusy] = useState(false);
  const set = <K extends keyof ChangeInfoBody>(k: K, value: ChangeInfoBody[K]) => setForm((f) => ({ ...f, [k]: value }));
  const save = async () => {
    setBusy(true);
    try {
      await api.put(`/ver/versions/${v.id}/change-info`, form);
      toast.success(t('ver.ci.saved'));
      await qc.invalidateQueries({ queryKey: ['ver'] });
      await qc.invalidateQueries({ queryKey: ['aut'] });
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  const options = [
    { value: 'major', title: t('ver.cc.major'), description: t('ver.ci.majorD', { n: nextNumber('major', v.basedOnLabel) }) },
    ...(first ? [] : [{ value: 'minor', title: t('ver.cc.minor'), description: t('ver.ci.minorD', { n: nextNumber('minor', v.basedOnLabel) }) }]),
  ];
  const text = (k: 'summaryEn' | 'summaryAr' | 'whatChangedEn' | 'whatChangedAr', label: string, dir: 'ltr' | 'rtl', help?: string) => (
    <Field label={label} help={help ?? t('ver.ci.chars', { n: (form[k] ?? '').length })}>
      {(fid, desc) => (
        <Textarea id={fid} aria-describedby={desc} dir={dir} rows={3} maxLength={MAX} disabled={locked} value={form[k] ?? ''}
          onChange={(e) => set(k, e.target.value || null)} data-testid={`ci-${k}`} />
      )}
    </Field>
  );
  return (
    <section aria-label={title} className="p-4 flex flex-col gap-4" data-testid="change-info">
      {locked && <div className="flex gap-2 items-start text-[13px] muted" role="note"><Lock className="ic shrink-0" aria-hidden />{t('ver.ci.locked')}</div>}
      <fieldset disabled={locked} className="flex flex-col gap-2">
        <legend className="label">{t('ver.ci.class')}</legend>
        <RadioCards name="change-class" label={t('ver.ci.class')} columns={4} value={form.changeClass ?? ''} onChange={(x) => set('changeClass', x as ChangeClass)} options={options} />
        {first && <span className="help">{t('ver.ci.minorFirst')}</span>}
      </fieldset>
      {text('summaryEn', t('ver.ci.summaryEn'), 'ltr', t('ver.ci.summaryHelp'))}
      {text('summaryAr', t('ver.ci.summaryAr'), 'rtl')}
      {text('whatChangedEn', t('ver.ci.whatEn'), 'ltr')}
      {text('whatChangedAr', t('ver.ci.whatAr'), 'rtl')}
      {v.whatChangedAiSourced && (
        <Checkbox label={t('ver.ci.confirm')} checked={form.whatChangedConfirmed} disabled={locked} onChange={(e) => set('whatChangedConfirmed', e.target.checked)} data-testid="ci-confirm" />
      )}
      {!locked && <Button onClick={() => void save()} disabled={busy} data-testid="ci-save"><Save className="ic" aria-hidden />{t('ver.ci.save')}</Button>}
    </section>
  );
}

/**
 * Editor change markers (M05 §7.4): clauses added or changed since the base version get an amber bar at their start edge.
 * Rendered in the editor header (an `action` slot) so it stays mounted; the bar itself is CSS keyed on each clause's stable key.
 */
export function ChangeMarkers({ view }: EditorPanelProps) {
  const { t } = useTranslation();
  const id = view.version.id;
  const lang = view.variant.language;
  const draft = view.version.status === 'draft';
  const meta = useApiQuery<VersionItem>(['ver', 'version', id], `/ver/versions/${id}`, { enabled: draft && !!view.version.basedOnLabel, retry: false });
  const base = meta.data?.version.basedOnVersionId ?? undefined;
  const cmp = useCompare(base, draft ? id : undefined, lang);
  // Re-compare after the author saves; the collab server stores the draft within its debounce (about 2 s).
  const { refetch } = cmp;
  useEffect(() => {
    if (!base) return undefined;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const onSaved = () => { clearTimeout(timer); timer = setTimeout(() => void refetch(), STORE_DELAY_MS); };
    window.addEventListener(DRAFT_SAVED_EVENT, onSaved);
    return () => { clearTimeout(timer); window.removeEventListener(DRAFT_SAVED_EVENT, onSaved); };
  }, [base, refetch]);
  const changed = useMemo(() => (cmp.data?.clauses ?? []).filter((c) => !c.heading && (c.change === 'added' || c.change === 'modified')), [cmp.data]);
  // Removed clauses have nothing to mark in the draft, but they count as changes in the legend.
  const removed = useMemo(() => (cmp.data?.clauses ?? []).filter((c) => !c.heading && c.change === 'removed').length, [cmp.data]);
  if (!draft || !view.version.basedOnLabel || changed.length + removed === 0) return null;
  const v = view.version.basedOnLabel.replace(/^v/i, '');
  const css = changed.map((c) => `.epms-doc .epms-clause[data-key="${CSS.escape(c.stableKey)}"]`).join(',\n');
  const added = changed.filter((c) => c.change === 'added').map((c) => `.epms-doc .epms-clause[data-key="${CSS.escape(c.stableKey)}"]`).join(',\n');
  return (
    <>
      {changed.length > 0 && <style data-testid="ver-marks">{`${css} { --ver-mark: var(--warning); }${added ? `\n${added} { --ver-mark: var(--green-mid); }` : ''}`}</style>}
      <Chip tone="amber" dot data-testid="ver-marks-legend">{t('ver.mark.legend', { count: changed.length + removed, v })}</Chip>
    </>
  );
}
