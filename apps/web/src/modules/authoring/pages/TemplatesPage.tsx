import { useEffect, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { DndContext, KeyboardSensor, PointerSensor, closestCenter, useSensor, useSensors, type DragEndEvent } from '@dnd-kit/core';
import { SortableContext, arrayMove, sortableKeyboardCoordinates, useSortable, verticalListSortingStrategy } from '@dnd-kit/sortable';
import { CSS } from '@dnd-kit/utilities';
import { ArrowDown, ArrowUp, GripVertical, LayoutTemplate, Lock, Plus, Trash2 } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, ApiError, useApiQuery } from '@epms/api-client';
import { Button, Card, CardHeader, Chip, Field, IconButton, Input, ScreenState, Skeleton, Switch, Textarea, toast, cn } from '@epms/ui';
import { Page } from '../../../pages/system';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import { DynIcon } from '../../adm/icons';
import { etag, fieldErrorsOf } from '../../adm/lib';
import type { AutSettings, TemplateInfo, TemplateSection, TemplateTypeRow } from '../types';

interface Row extends TemplateSection { uid: string }
const uid = () => crypto.randomUUID();
const toKey = (s: string) => s.toLowerCase().normalize('NFKD').replace(/[^a-z0-9]+/g, '_').replace(/^_+|_+$/g, '').slice(0, 40);

/** Document templates (M04 §7.3): sections per document type, with mandatory flags and guidance; saving creates a new version. */
export function TemplatesPage() {
  const { t } = useTranslation();
  const L = useBilingual();
  const types = useApiQuery<TemplateTypeRow[]>(['aut', 'templates'], '/aut/templates');
  const [selected, setSelected] = useState<string | null>(null);
  const current = selected ?? types.data?.[0]?.typeCode ?? null;
  const row = types.data?.find((x) => x.typeCode === current);
  return (
    <Page title={t('aut.tpl.title')} subtitle={t('aut.tpl.sub')}>
      <div className="grid lg:grid-cols-[300px_1fr] gap-4">
        <div className="flex flex-col gap-4">
          <Card>
            <CardHeader title={t('aut.tpl.types')} icon={<LayoutTemplate />} />
            {types.isPending ? <div className="card-b"><Skeleton className="h-40" /></div> : types.error ? <ScreenState kind="error" traceId={types.error.traceId} onRetry={() => void types.refetch()} /> : (
              <nav aria-label={t('aut.tpl.types')} className="p-2"><ul className="secmenu flex flex-col gap-0.5">
                {types.data.map((x) => (
                  <li key={x.typeCode}>
                    <button type="button" className={cn('w-full flex items-center gap-3 px-3 py-2 rounded-xl text-start hover:bg-[var(--surface-2)]', x.typeCode === current && 'bg-[var(--brand-soft)]')}
                      aria-current={x.typeCode === current ? 'true' : undefined} onClick={() => setSelected(x.typeCode)} data-type={x.typeCode}>
                      <span className="tile sm t-navy" aria-hidden><DynIcon name={x.icon} /></span>
                      <span className="flex-1 min-w-0"><span className="block font-semibold text-[13.5px] truncate">{L(x.nameEn, x.nameAr)}</span>
                        <span className="block text-[11.5px] muted">{x.templateId ? t('aut.tpl.status', { v: x.version, n: x.sections, m: x.mandatory }) : t('aut.tpl.none')}</span></span>
                      {x.templateId ? <Chip tone="green">{t('aut.tpl.active')}</Chip> : <Chip tone="grey">{t('aut.tpl.missing')}</Chip>}
                    </button>
                  </li>
                ))}
              </ul></nav>
            )}
          </Card>
          <SettingsCard />
        </div>
        {row ? <TemplateEditor key={row.typeCode + (row.version ?? 0)} row={row} /> : <Card><Skeleton className="h-80 m-4" /></Card>}
      </div>
    </Page>
  );
}

function TemplateEditor({ row }: { row: TemplateTypeRow }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const onError = useApiErrorToast();
  const qc = useQueryClient();
  const tpl = useApiQuery<TemplateInfo>(['aut', 'template-id', row.templateId], `/aut/templates/${row.templateId}`, { enabled: !!row.templateId });
  const [rows, setRows] = useState<Row[] | null>(row.templateId ? null : []);
  const [names, setNames] = useState({ en: `${row.nameEn} template`, ar: `قالب ${row.nameAr}` });
  const [busy, setBusy] = useState(false);
  const [errors, setErrors] = useState<Record<string, string>>({});
  useEffect(() => {
    if (tpl.data) { setRows(tpl.data.sections.map((s) => ({ ...s, uid: uid() }))); setNames({ en: tpl.data.nameEn, ar: tpl.data.nameAr }); }
  }, [tpl.data]);
  const sensors = useSensors(useSensor(PointerSensor, { activationConstraint: { distance: 4 } }), useSensor(KeyboardSensor, { coordinateGetter: sortableKeyboardCoordinates }));

  if (!rows) return <Card><div className="card-b"><Skeleton className="h-80" /></div></Card>;
  const update = (i: number, patch: Partial<Row>) => setRows(rows.map((r, j) => (j === i ? { ...r, ...patch } : r)));
  const move = (i: number, d: -1 | 1) => { const j = i + d; if (j < 0 || j >= rows.length) return; setRows(arrayMove(rows, i, j)); toast.info(t('aut.tpl.moved', { n: j + 1 })); };
  const onDragEnd = (e: DragEndEvent) => {
    if (!e.over || e.active.id === e.over.id) return;
    setRows(arrayMove(rows, rows.findIndex((r) => r.uid === e.active.id), rows.findIndex((r) => r.uid === e.over!.id)));
  };
  const validate = () => {
    const e: Record<string, string> = {};
    rows.forEach((r, i) => { if (!r.titleEn.trim()) e[`${i}.titleEn`] = t('aut.new.err.required'); if (!r.titleAr.trim()) e[`${i}.titleAr`] = t('aut.new.err.required'); });
    if (!rows.length) e.sections = t('aut.tpl.needOne');
    setErrors(e);
    return !Object.keys(e).length;
  };
  const save = async () => {
    if (!validate()) { setTimeout(() => (document.querySelector('[aria-invalid="true"]') as HTMLElement | null)?.focus(), 0); return; }
    setBusy(true);
    const used = new Set<string>();
    const sections = rows.map((r) => {
      let key = r.key || toKey(r.titleEn) || 'section';
      while (used.has(key)) key = `${key}_2`;
      used.add(key);
      return { key, titleEn: r.titleEn.trim(), titleAr: r.titleAr.trim(), guidanceEn: r.guidanceEn?.trim() || null, guidanceAr: r.guidanceAr?.trim() || null, mandatory: r.mandatory };
    });
    const body = { typeCode: row.typeCode, nameEn: names.en.trim(), nameAr: names.ar.trim(), sections };
    try {
      if (row.templateId) await api.put(`/aut/templates/${row.templateId}`, body); else await api.post('/aut/templates', body);
      toast.success(t('aut.tpl.saved'));
      await qc.invalidateQueries({ queryKey: ['aut'] });
    } catch (e) {
      const fe = fieldErrorsOf(e);
      if (fe) setErrors(Object.fromEntries(Object.entries(fe).map(([k]) => [k, t('aut.new.err.invalid')])));
      onError(e);
    } finally { setBusy(false); }
  };

  return (
    <Card data-testid="template-editor">
      <CardHeader title={L(row.nameEn, row.nameAr)} subtitle={row.templateId ? t('aut.tpl.editing', { v: row.version }) : t('aut.tpl.creating')}
        actions={<Button variant="primary" size="sm" loading={busy} onClick={() => void save()} data-testid="template-save">{t('aut.tpl.save')}</Button>} />
      <div className="card-b flex flex-col gap-4">
        <div className="grid sm:grid-cols-2 gap-4">
          <Field label={t('aut.tpl.nameEn')}>{(id) => <Input id={id} dir="ltr" value={names.en} onChange={(e) => setNames({ ...names, en: e.target.value })} />}</Field>
          <Field label={t('aut.tpl.nameAr')}>{(id) => <Input id={id} dir="rtl" value={names.ar} onChange={(e) => setNames({ ...names, ar: e.target.value })} />}</Field>
        </div>
        <p className="text-[12.5px] muted">{t('aut.tpl.help')}</p>
        {errors.sections && <p className="err" role="alert">{errors.sections}</p>}
        <DndContext sensors={sensors} collisionDetection={closestCenter} onDragEnd={onDragEnd}>
          <SortableContext items={rows.map((r) => r.uid)} strategy={verticalListSortingStrategy}>
            <ol className="flex flex-col gap-3" data-testid="template-sections">
              {rows.map((r, i) => (
                <SectionBlock key={r.uid} r={r} i={i} count={rows.length} errors={errors} onChange={(p) => update(i, p)} onMove={(d) => move(i, d)}
                  onRemove={() => setRows(rows.filter((x) => x.uid !== r.uid))} />
              ))}
            </ol>
          </SortableContext>
        </DndContext>
        <Button variant="secondary" size="sm" icon={<Plus />} className="self-start" data-testid="template-add"
          onClick={() => setRows([...rows, { uid: uid(), key: '', titleEn: '', titleAr: '', guidanceEn: '', guidanceAr: '', mandatory: false }])}>{t('aut.tpl.add')}</Button>
      </div>
    </Card>
  );
}

function SectionBlock({ r, i, count, errors, onChange, onMove, onRemove }: {
  r: Row; i: number; count: number; errors: Record<string, string>; onChange: (p: Partial<Row>) => void; onMove: (d: -1 | 1) => void; onRemove: () => void;
}) {
  const { t } = useTranslation();
  const s = useSortable({ id: r.uid });
  const style = { transform: CSS.Transform.toString(s.transform), transition: s.transition };
  return (
    <li ref={s.setNodeRef} style={style} className={cn('rounded-2xl border border-[var(--border)] p-3 bg-[var(--surface)]', s.isDragging && 'shadow-lg z-10 relative')} data-section-row={i}
      aria-label={t('aut.tpl.sectionN', { n: i + 1 })}>
      <div className="flex items-center gap-2 mb-3">
        <button type="button" className="icon-btn cursor-grab" aria-label={t('aut.tpl.drag', { n: i + 1 })} {...s.attributes} {...s.listeners}><span className="ic" aria-hidden><GripVertical /></span></button>
        <span className="clause-n">{i + 1}.</span>
        <span className="font-semibold flex-1 truncate" dir="auto">{r.titleEn || r.titleAr || t('aut.tpl.untitled')}</span>
        {r.mandatory && <Lock className="ic muted" aria-hidden />}
        <Switch label={t('aut.tpl.mandatory')} checked={r.mandatory} onChange={(e) => onChange({ mandatory: e.target.checked })} />
        <IconButton label={t('aut.tpl.up')} disabled={i === 0} onClick={() => onMove(-1)}><ArrowUp /></IconButton>
        <IconButton label={t('aut.tpl.down')} disabled={i === count - 1} onClick={() => onMove(1)}><ArrowDown /></IconButton>
        <IconButton label={t('aut.tpl.remove')} tone="danger" onClick={onRemove}><Trash2 /></IconButton>
      </div>
      <div className="grid sm:grid-cols-2 gap-3">
        <Field label={t('aut.tpl.titleEn')} required error={errors[`${i}.titleEn`]}>{(id, d) => <Input id={id} aria-describedby={d} dir="ltr" invalid={!!errors[`${i}.titleEn`]} value={r.titleEn} onChange={(e) => onChange({ titleEn: e.target.value })} />}</Field>
        <Field label={t('aut.tpl.titleAr')} required error={errors[`${i}.titleAr`]}>{(id, d) => <Input id={id} aria-describedby={d} dir="rtl" invalid={!!errors[`${i}.titleAr`]} value={r.titleAr} onChange={(e) => onChange({ titleAr: e.target.value })} />}</Field>
        <Field label={t('aut.tpl.guidanceEn')}>{(id) => <Textarea id={id} dir="ltr" rows={2} value={r.guidanceEn ?? ''} onChange={(e) => onChange({ guidanceEn: e.target.value })} />}</Field>
        <Field label={t('aut.tpl.guidanceAr')}>{(id) => <Textarea id={id} dir="rtl" rows={2} value={r.guidanceAr ?? ''} onChange={(e) => onChange({ guidanceAr: e.target.value })} />}</Field>
      </div>
    </li>
  );
}

function SettingsCard() {
  const { t } = useTranslation();
  const onError = useApiErrorToast();
  const qc = useQueryClient();
  const s = useApiQuery<AutSettings>(['aut', 'settings'], '/aut/settings');
  const [mb, setMb] = useState('');
  const [conv, setConv] = useState(true);
  const [busy, setBusy] = useState(false);
  useEffect(() => { if (s.data) { setMb(String(s.data.maxAttachmentMb)); setConv(s.data.allowDocxConvert); } }, [s.data]);
  const n = Number(mb);
  const invalid = !Number.isInteger(n) || n < 1 || n > 500;
  const save = async () => {
    if (!s.data || invalid) return;
    setBusy(true);
    try { await api.put('/aut/settings', { maxAttachmentMb: n, allowDocxConvert: conv }, etag(s.data.version)); toast.success(t('aut.set.saved')); await qc.invalidateQueries({ queryKey: ['aut', 'settings'] }); }
    catch (e) { if (e instanceof ApiError && e.status === 412) { toast.error(t('aut.det.stale')); void s.refetch(); } else onError(e); } finally { setBusy(false); }
  };
  return (
    <Card data-testid="aut-settings">
      <CardHeader title={t('aut.set.title')} />
      <div className="card-b flex flex-col gap-3">
        {s.isPending ? <Skeleton className="h-20" /> : <>
          <Field label={t('aut.set.maxMb')} error={invalid ? t('aut.set.maxMbErr') : undefined}>
            {(id, d) => <Input id={id} aria-describedby={d} type="number" inputMode="numeric" dir="ltr" min={1} max={500} value={mb} invalid={invalid} onChange={(e) => setMb(e.target.value)} />}
          </Field>
          <Switch label={t('aut.set.convert')} checked={conv} onChange={(e) => setConv(e.target.checked)} />
          <Button variant="secondary" size="sm" className="self-start" loading={busy} disabled={invalid} onClick={() => void save()}>{t('common.save')}</Button>
        </>}
      </div>
    </Card>
  );
}
