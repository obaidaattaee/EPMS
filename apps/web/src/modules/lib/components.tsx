import { useEffect, useState, type ReactNode } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { Bookmark, Filter, Plus, Search, Trash2 } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Button, DropdownMenu, Field, Input, Modal, Select, toast, type SelectOption } from '@epms/ui';
import { useApiErrorToast } from '../iam/lib';
import type { SavedView } from './types';

export type Filters = Record<string, string>;

export function useDebounced<T>(value: T, ms = 250) {
  const [v, setV] = useState(value);
  useEffect(() => { const h = setTimeout(() => setV(value), ms); return () => clearTimeout(h); }, [value, ms]);
  return v;
}

/** Search box + Filters toggle (with the active count) + saved views, as in the mockup's toolbar. */
export function Toolbar({ q, onQ, placeholder, filterCount, filtersOpen, onToggleFilters, children }: {
  q: string; onQ: (q: string) => void; placeholder: string; filterCount: number; filtersOpen: boolean; onToggleFilters: () => void; children?: ReactNode;
}) {
  const { t } = useTranslation();
  return (
    <div className="flex flex-wrap items-center gap-2 px-4 py-3 border-b border-[var(--border)]">
      <div className="relative flex-1 min-w-[220px]">
        <Search className="ic absolute top-1/2 -translate-y-1/2 start-3 muted pointer-events-none" aria-hidden />
        <Input type="search" value={q} onChange={(e) => onQ(e.target.value)} placeholder={placeholder} aria-label={placeholder} className="ps-9" data-testid="list-search" />
      </div>
      <Button variant="secondary" size="sm" icon={<Filter />} aria-expanded={filtersOpen} onClick={onToggleFilters} data-testid="toggle-filters">
        {filterCount ? t('lib.filtersN', { n: filterCount }) : t('lib.filters')}
      </Button>
      {children}
    </div>
  );
}

export function FilterSelect({ label, value, onChange, options }: { label: string; value: string; onChange: (v: string) => void; options: readonly SelectOption[] }) {
  const { t } = useTranslation();
  return (
    <Field label={label}>
      {(id) => <Select id={id} value={value} onChange={(e) => onChange(e.target.value)} options={[{ value: '', label: t('lib.any') }, ...options]} />}
    </Field>
  );
}

/** Saved views of a screen: apply, save the current filters under a name, delete. */
export function SavedViewsMenu({ screen, current, onApply }: { screen: 'library' | 'documents'; current: Filters; onApply: (q: Filters) => void }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const views = useApiQuery<SavedView[]>(['lib', 'views', screen], `/lib/me/saved-views?screen=${screen}`);
  const [open, setOpen] = useState(false);
  const [name, setName] = useState('');
  const [err, setErr] = useState<string | undefined>();
  const [busy, setBusy] = useState(false);
  const refresh = () => qc.invalidateQueries({ queryKey: ['lib', 'views', screen] });

  const save = async () => {
    if (!name.trim()) { setErr(t('adm.err.required')); return; }
    setBusy(true);
    try {
      const query = Object.fromEntries(Object.entries(current).filter(([, v]) => v));
      await api.post('/lib/me/saved-views', { screen, name: name.trim(), query, isDefault: false });
      toast.success(t('lib.viewSaved'));
      setOpen(false); setName(''); setErr(undefined);
      await refresh();
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  const remove = async (v: SavedView) => {
    try { await api.delete(`/lib/me/saved-views/${v.id}`); toast.success(t('lib.viewDeleted')); await refresh(); } catch (e) { onError(e); }
  };

  const list = views.data ?? [];
  return (
    <>
      <DropdownMenu
        trigger={<Button variant="secondary" size="sm" icon={<Bookmark />} data-testid="saved-views">{t('lib.savedViews')}</Button>}
        sections={[
          { items: list.length ? list.map((v) => ({ id: v.id, label: v.name, onSelect: () => onApply(v.query) })) : [{ id: 'none', label: <span className="muted">{t('lib.noViews')}</span> }] },
          ...(list.length ? [{ label: t('common.delete'), items: list.map((v) => ({ id: `del-${v.id}`, label: t('lib.deleteView', { name: v.name }), icon: <Trash2 />, danger: true, onSelect: () => void remove(v) })) }] : []),
          { items: [{ id: 'save', label: t('lib.saveView'), icon: <Plus />, onSelect: () => setOpen(true) }] },
        ]}
      />
      <Modal open={open} onOpenChange={setOpen} title={t('lib.saveViewT')} closeLabel={t('hdr.close')}
        footer={<><Button variant="ghost" onClick={() => setOpen(false)}>{t('common.cancel')}</Button><Button variant="primary" loading={busy} onClick={() => void save()} data-testid="save-view-confirm">{t('common.save')}</Button></>}>
        <Field label={t('lib.viewName')} required error={err}>
          {(id, d) => <Input id={id} aria-describedby={d} value={name} invalid={!!err} onChange={(e) => setName(e.target.value)} maxLength={80} autoFocus
            onKeyDown={(e) => { if (e.key === 'Enter') void save(); }} />}
        </Field>
      </Modal>
    </>
  );
}
