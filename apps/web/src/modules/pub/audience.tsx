import { useMemo, useState } from 'react';
import { X } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { Checkbox, IconButton, Input, Popover, Select, Switch } from '@epms/ui';
import { useBilingual } from '../iam/lib';
import { PeoplePicker } from '../authoring/components';
import { ATTRS, RESTRICTED_ATTRS, attrOptions, signed, useNum } from './lib';
import type { AudienceLine, AudienceOptions } from './types';

/** One audience rule line (M09 wizard step 2, M10 New campaign): include/exclude, attribute, values, live delta. */
export function RuleRow({ index, line, restricted, options: all, delta, people, onPeople, onChange, onRemove }: {
  index: number; line: AudienceLine; restricted: boolean; options: AudienceOptions; delta: number | undefined; people: Record<string, string>;
  onPeople: (id: string, label: string) => void; onChange: (l: AudienceLine) => void; onRemove: () => void;
}) {
  const { t } = useTranslation();
  const L = useBilingual();
  const num = useNum();
  const [open, setOpen] = useState(false);
  const [filter, setFilter] = useState('');
  const attrs = restricted ? RESTRICTED_ATTRS : ATTRS;
  const options = useMemo(() => attrOptions(line.attr, all, L, t), [line.attr, all, L, t]);
  const labelOf = (v: string) => line.attr === 'user' ? people[v] ?? t('pub.w.person') : options.find((o) => o.value === v)?.label ?? v;
  const exclude = line.mode === 'exclude';
  const toggle = (v: string) => onChange({ ...line, values: line.values.includes(v) ? line.values.filter((x) => x !== v) : [...line.values, v] });
  const shown = options.filter((o) => !filter || o.label.toLowerCase().includes(filter.toLowerCase()));
  const n = index + 1;
  return (
    <div className={`flex flex-wrap items-center gap-2 p-3 rounded-xl border border-[var(--border)]${exclude ? ' bg-[var(--danger-soft)]/40' : ''}`} data-testid="rule-row" data-mode={line.mode}>
      <Select aria-label={t('pub.w.modeN', { n })} className="input-sm !w-auto" value={line.mode} onChange={(e) => onChange({ ...line, mode: e.target.value as AudienceLine['mode'] })}
        options={[{ value: 'include', label: t('pub.w.include') }, { value: 'exclude', label: t('pub.w.exclude') }]} data-testid="rule-mode" />
      <Select aria-label={t('pub.w.attrN', { n })} className="input-sm !w-auto" value={line.attr} onChange={(e) => onChange({ ...line, attr: e.target.value as AudienceLine['attr'], values: [] })}
        options={attrs.map((a) => ({ value: a, label: t(`pub.a.${a}`) }))} data-testid="rule-attr" />
      {line.attr !== 'all' && <span className="text-[12.5px] muted">{t('pub.w.is')}</span>}
      <div className="flex flex-wrap items-center gap-1.5 flex-1 min-w-[160px]">
        {line.attr === 'all'
          ? <span className="tag !bg-[var(--brand-soft)] c-brand">{t('pub.w.allPeople')}</span>
          : line.values.map((v) => (
            <span key={v} className="tag !bg-[var(--brand-soft)] c-brand inline-flex items-center gap-1" data-testid="rule-value">
              {labelOf(v)}
              <button type="button" className="opacity-70 hover:opacity-100" aria-label={t('pub.w.removeValue', { v: labelOf(v) })} onClick={() => toggle(v)}><X className="w-3 h-3" aria-hidden /></button>
            </span>
          ))}
        {line.attr === 'user' && (
          <div className="min-w-[220px]"><PeoplePicker value={null} onChange={(id, label) => { onPeople(id, label); if (!line.values.includes(id)) onChange({ ...line, values: [...line.values, id] }); }} /></div>
        )}
        {line.attr !== 'all' && line.attr !== 'user' && (
          <Popover open={open} onOpenChange={setOpen} label={t('pub.w.add')} className="w-72"
            trigger={<button type="button" className="tag" data-testid="rule-add">+ {t('pub.w.add')}</button>}>
            <div className="flex flex-col gap-2 p-1" data-testid="rule-picker">
              {options.length > 8 && <Input inputSize="sm" placeholder={t('pub.w.search')} aria-label={t('pub.w.search')} value={filter} onChange={(e) => setFilter(e.target.value)} />}
              <ul className="max-h-64 overflow-y-auto flex flex-col">
                {shown.map((o) => (
                  <li key={o.value} className={o.parent && line.attr === 'org_unit' ? 'ps-4' : ''}>
                    <Checkbox label={o.label} checked={line.values.includes(o.value)} onChange={() => toggle(o.value)} />
                  </li>
                ))}
              </ul>
              {line.attr === 'org_unit' && <Switch label={t('pub.w.subUnits')} checked={line.includeDescendants} onChange={(e) => onChange({ ...line, includeDescendants: e.target.checked })} />}
            </div>
          </Popover>
        )}
      </div>
      <span className={`text-[12px] font-semibold num min-w-[3.5rem] text-end ${exclude ? 'text-[var(--danger-ink)]' : 'text-[var(--success-ink)]'}`} data-testid="rule-delta" dir="ltr">
        {delta === undefined ? '—' : signed(delta, num)}
      </span>
      <IconButton label={t('pub.w.removeRule', { n })} tone="danger" onClick={onRemove} data-testid="rule-remove"><X /></IconButton>
    </div>
  );
}
