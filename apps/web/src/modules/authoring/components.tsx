import { useEffect, useMemo, useState } from 'react';
import { useTranslation } from '@epms/i18n';
import { api } from '@epms/api-client';
import { Combobox } from '@epms/ui';
import { useBilingual } from '../iam/lib';

export interface LookupUser { id: string; nameEn: string; nameAr: string | null; initials: string; avatarColor: string; orgUnitEn: string | null; orgUnitAr: string | null; status: string }

/** Debounced directory search (GET /iam/users/lookup), active people only. */
export function usePeopleSearch(initial = '') {
  const [q, setQ] = useState(initial);
  const [items, setItems] = useState<LookupUser[]>([]);
  useEffect(() => {
    const ctrl = new AbortController();
    const h = setTimeout(() => {
      api.get<LookupUser[]>(`/iam/users/lookup?q=${encodeURIComponent(q)}`, ctrl.signal)
        .then((r) => setItems(r.filter((u) => u.status === 'active')))
        .catch(() => { /* typing on: the next search replaces this one */ });
    }, 200);
    return () => { clearTimeout(h); ctrl.abort(); };
  }, [q]);
  return { q, setQ, items };
}

/** A searchable person select backed by the directory. */
export function PeoplePicker({ id, value, valueLabel, onChange, invalid, describedBy }: {
  id?: string; value: string | null; valueLabel?: string; onChange: (id: string, label: string) => void; invalid?: boolean; describedBy?: string;
}) {
  const { t } = useTranslation();
  const L = useBilingual();
  const s = usePeopleSearch();
  const options = useMemo(() => s.items.map((u) => ({ value: u.id, label: `${L(u.nameEn, u.nameAr)}${u.orgUnitEn ? ` · ${L(u.orgUnitEn, u.orgUnitAr)}` : ''}` })), [s.items, L]);
  return (
    <Combobox id={id} options={options} value={value} selectedLabel={valueLabel} invalid={invalid} aria-describedby={describedBy}
      onChange={(v) => onChange(v, L(s.items.find((u) => u.id === v)?.nameEn, s.items.find((u) => u.id === v)?.nameAr))}
      onQueryChange={s.setQ} placeholder={t('aut.people.pick')} searchPlaceholder={t('aut.people.search')} emptyText={t('aut.people.none')} />
  );
}
