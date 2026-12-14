import { useState } from 'react';
import { useTranslation } from '@epms/i18n';
import { useApiQuery } from '@epms/api-client';
import { Combobox } from '@epms/ui';
import { useBilingual } from '../iam/lib';
import { CMP_KEY } from './lib';
import type { ControlInfo } from './types';

/** Searchable control picker over /controls/search (code or title). */
export function ControlPicker({ value, onChange, id, exclude }: { value: ControlInfo | null; onChange: (c: ControlInfo | null) => void; id?: string; exclude?: string }) {
  const { t } = useTranslation();
  const bi = useBilingual();
  const [q, setQ] = useState('');
  const res = useApiQuery<{ items: ControlInfo[] }>([...CMP_KEY, 'control-search', q], `/controls/search?limit=30&q=${encodeURIComponent(q)}`);
  const items = (res.data?.items ?? []).filter((c) => c.id !== exclude);
  return (
    <Combobox id={id} value={value?.id ?? ''} onQueryChange={setQ} placeholder={t('cmp.pick.placeholder')} searchPlaceholder={t('cmp.pick.search')} emptyText={t('cmp.pick.empty')}
      selectedLabel={value ? `${value.code} · ${bi(value.titleEn, value.titleAr)}` : undefined}
      options={items.map((c) => ({ value: c.id, label: `${c.code} · ${bi(c.titleEn, c.titleAr)} (${c.frameworkShort})` }))}
      onChange={(v) => onChange(items.find((c) => c.id === v) ?? null)} />
  );
}
