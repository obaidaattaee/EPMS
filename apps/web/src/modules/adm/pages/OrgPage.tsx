import { useMemo, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import {
  BadgeCheck, Briefcase, Building, Building2, CornerDownRight, FolderInput, MapPin, PenLine, Plus, Power, PowerOff, Trash2, Upload, UserMinus, UserPlus, Users, UsersRound,
} from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, request, useApiQuery } from '@epms/api-client';
import { anyOf, perm } from '@epms/permissions';
import { Avatar, Button, Card, CardHeader, Checkbox, Chip, Drawer, Field, IconButton, Input, KpiSkeleton, KpiTile, Modal, RadioCards, ScreenState, Select, TableSkeleton, Tag, toast, cn } from '@epms/ui';
import { Page } from '../../../pages/system';
import { useSession } from '../../../lib/session';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import { ConfirmModal, NameFields, PersonPicker, SectionMenu, Stat, useErrText, useSection } from '../components';
import { etag, fieldErrorsOf } from '../lib';
import type { GroupDetailDto, GroupDto, JobTitleDto, LocationDto, OrgStatsDto, OrgUnitDetailDto, OrgUnitDto, SaveOrgUnitRequest } from '../types';

const SECTIONS = ['units', 'locations', 'titles', 'groups'] as const;
type Section = (typeof SECTIONS)[number];
// Employment types of the user record (UserEmploymentTypes), not role keys.
// eslint-disable-next-line epms/no-role-checks
const EMPLOYMENT = ['employee', 'contractor', 'intern', 'external'] as const;

export function OrgPage() {
  const { t } = useTranslation();
  const { can } = useSession();
  const [section, go] = useSection<Section>('org', SECTIONS);
  const stats = useApiQuery<OrgStatsDto>(['adm', 'org', 'stats'], '/adm/org/stats');
  const s = stats.data;
  const sections = [
    { id: 'units' as const, icon: Building2, tone: 't-teal', count: s?.units },
    { id: 'locations' as const, icon: MapPin, tone: 't-sky', count: s?.locations },
    { id: 'titles' as const, icon: Briefcase, tone: 't-gold', count: s?.jobTitles },
    { id: 'groups' as const, icon: UsersRound, tone: 't-violet', count: s?.groups },
  ];

  return (
    <Page title={t('nav.org')} subtitle={t('adm.org.sub')} actions={can(anyOf(perm('import.run'), perm('config.org')))
      ? <Link to="/$page" params={{ page: 'import-center' }} className="btn btn-secondary"><Upload className="ic" aria-hidden />{t('adm.org.import')}</Link> : undefined}>
      {stats.isPending ? <div className="grid grid-cols-2 lg:grid-cols-4 gap-4"><KpiSkeleton /><KpiSkeleton /><KpiSkeleton /><KpiSkeleton /></div> : s && (
        <div className="grid grid-cols-2 lg:grid-cols-4 gap-4" data-testid="org-kpis">
          <KpiTile label={t('adm.org.kpi.people')} value={s.activeUsers} icon={<Users />} tone="green" />
          <KpiTile label={t('adm.org.kpi.units')} value={s.units} icon={<Building2 />} tone="navy" />
          <KpiTile label={t('adm.org.kpi.locations')} value={s.locations} icon={<MapPin />} tone="sky" />
          <KpiTile label={t('adm.org.kpi.groups')} value={s.groups} icon={<UsersRound />} tone="violet" />
        </div>
      )}
      <div className="grid grid-cols-1 lg:grid-cols-[250px_1fr] gap-4 mt-4">
        <SectionMenu sections={sections} value={section} onChange={go} label={t('adm.org.menu')} prefix="adm.org.s" />
        <div className="min-w-0">
          {section === 'units' && <UnitsSection />}
          {section === 'locations' && <LocationsSection />}
          {section === 'titles' && <TitlesSection />}
          {section === 'groups' && <GroupsSection />}
        </div>
      </div>
    </Page>
  );
}

function useRefresh() {
  const qc = useQueryClient();
  return () => qc.invalidateQueries({ queryKey: ['adm'] });
}

/* ---------- Units ---------- */

interface TreeRow { unit: OrgUnitDto; depth: number }

function flatten(units: OrgUnitDto[]): TreeRow[] {
  const kids = new Map<string | null, OrgUnitDto[]>();
  const ids = new Set(units.map((u) => u.id));
  for (const u of units) {
    const p = u.parentId && ids.has(u.parentId) ? u.parentId : null;
    kids.set(p, [...(kids.get(p) ?? []), u]);
  }
  const out: TreeRow[] = [];
  const walk = (p: string | null, depth: number) => {
    for (const u of [...(kids.get(p) ?? [])].sort((a, b) => a.sort - b.sort || a.code.localeCompare(b.code))) { out.push({ unit: u, depth }); walk(u.id, depth + 1); }
  };
  walk(null, 0);
  return out;
}

function descendants(units: OrgUnitDto[], id: string): Set<string> {
  const out = new Set([id]);
  let grew = true;
  while (grew) {
    grew = false;
    for (const u of units) if (u.parentId && out.has(u.parentId) && !out.has(u.id)) { out.add(u.id); grew = true; }
  }
  return out;
}

function UnitsSection() {
  const { t } = useTranslation();
  const L = useBilingual();
  const onError = useApiErrorToast();
  const refresh = useRefresh();
  const [showInactive, setShowInactive] = useState(false);
  const list = useApiQuery<OrgUnitDto[]>(['adm', 'org-units', showInactive], `/adm/org-units${showInactive ? '?includeInactive=true' : ''}`);
  const rows = useMemo(() => flatten(list.data ?? []), [list.data]);
  const [selected, setSelected] = useState<string | null>(null);
  const sel = selected && rows.some((r) => r.unit.id === selected) ? selected : rows[0]?.unit.id ?? null;
  const detail = useApiQuery<OrgUnitDetailDto>(['adm', 'org-unit', sel], `/adm/org-units/${sel}`, { enabled: !!sel });
  const [editing, setEditing] = useState<{ unit: OrgUnitDto | null; parentId: string | null; move?: boolean } | null>(null);
  const [confirm, setConfirm] = useState<'delete' | 'deactivate' | null>(null);
  const [busy, setBusy] = useState(false);
  const d = detail.data;

  const act = async (fn: () => Promise<unknown>, msg: string) => {
    setBusy(true);
    try { await fn(); toast.success(msg); await refresh(); } catch (e) { onError(e); } finally { setBusy(false); setConfirm(null); }
  };

  return (
    <Card data-testid="units-section">
      <CardHeader title={t('adm.org.s.units')} subtitle={t('adm.org.unitsSub')} icon={<Building2 />} count={list.data?.length}
        actions={<>
          <Checkbox label={t('adm.showInactive')} checked={showInactive} onChange={(e) => setShowInactive(e.target.checked)} />
          <Button size="sm" variant="primary" icon={<Plus />} onClick={() => setEditing({ unit: null, parentId: sel })} data-testid="unit-add">{t('adm.org.addUnit')}</Button>
        </>} />
      {list.isPending ? <TableSkeleton rows={8} cols={2} /> : list.error ? <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /> : rows.length === 0 ? (
        <ScreenState kind="empty" title={t('adm.org.noUnits')} description={t('adm.org.noUnitsD')} />
      ) : (
        <div className="grid xl:grid-cols-[340px_1fr]">
          <div className="p-3 xl:border-e border-[var(--border)] max-h-[640px] overflow-y-auto">
            <ul aria-label={t('adm.org.tree')} data-testid="org-tree">
              {rows.map(({ unit: u, depth }) => (
                <li key={u.id}>
                  <button type="button" onClick={() => setSelected(u.id)} style={{ paddingInlineStart: 8 + depth * 18 }} aria-current={sel === u.id ? 'true' : undefined}
                    className={cn('w-full flex items-center gap-2 py-2 pe-2 rounded-lg text-[13px] text-start hover:bg-[var(--surface-2)]', sel === u.id && 'bg-[var(--feature)] font-semibold', !u.active && 'opacity-60')}>
                    {depth === 0 ? <Building className="ic c-gold" aria-hidden /> : <CornerDownRight className="ic muted flip-rtl" aria-hidden />}
                    <span className="flex-1 truncate">{L(u.nameEn, u.nameAr)}</span>
                    {u.headVacant && <span className="w-2 h-2 rounded-full bg-[var(--warning)]" role="img" aria-label={t('adm.org.headVacant')} />}
                    <span className="text-[11px] muted num" aria-label={t('adm.org.peopleN', { n: u.people })}>{u.people}</span>
                  </button>
                </li>
              ))}
            </ul>
          </div>
          <div className="p-5 min-w-0" data-testid="unit-detail">
            {detail.isPending ? <TableSkeleton rows={4} cols={3} /> : detail.error ? <ScreenState kind="error" traceId={detail.error.traceId} onRetry={() => void detail.refetch()} /> : d && (
              <>
                <div className="flex items-start gap-3 flex-wrap">
                  <span className="tile lg t-teal"><Building2 className="ic" aria-hidden /></span>
                  <div className="flex-1 min-w-0">
                    <h3 className="font-bold text-[17px]">{L(d.unit.nameEn, d.unit.nameAr)}</h3>
                    <div className="text-[12px] muted flex gap-2 items-center flex-wrap mt-1">
                      <span dir="ltr">{d.unit.code}</span>
                      {!d.unit.active && <Chip tone="slate">{t('adm.inactive')}</Chip>}
                      {d.unit.headVacant && <Chip tone="amber">{t('adm.org.headVacant')}</Chip>}
                      <Tag>{t(`adm.source.${d.unit.source}`)}</Tag>
                    </div>
                  </div>
                  <div className="flex gap-1 flex-wrap">
                    <IconButton label={t('common.edit')} onClick={() => setEditing({ unit: d.unit, parentId: d.unit.parentId })} data-testid="unit-edit"><PenLine /></IconButton>
                    <IconButton label={t('adm.org.moveTo')} onClick={() => setEditing({ unit: d.unit, parentId: d.unit.parentId, move: true })} data-testid="unit-move"><FolderInput /></IconButton>
                    {d.unit.active
                      ? <IconButton label={t('adm.deactivate')} onClick={() => setConfirm('deactivate')} data-testid="unit-deactivate"><PowerOff /></IconButton>
                      : <IconButton label={t('adm.activate')} onClick={() => void act(() => request(`/adm/org-units/${d.unit.id}/activate`, { method: 'POST', ifMatch: etag(d.unit.version) }), t('adm.activated'))}><Power /></IconButton>}
                    <IconButton tone="danger" label={t('common.delete')} onClick={() => setConfirm('delete')} data-testid="unit-delete"><Trash2 /></IconButton>
                  </div>
                </div>
                <div className="grid sm:grid-cols-2 xl:grid-cols-[2fr_1fr_1fr_1fr] gap-3 mt-4">
                  <Stat label={t('adm.org.head')}>{d.head
                    ? <div className="flex items-center gap-2 min-w-0"><Avatar name={L(d.head.nameEn, d.head.nameAr)} seed={d.head.id} size="sm" /><b className="text-[13px] truncate">{L(d.head.nameEn, d.head.nameAr)}</b></div>
                    : <span className="text-[13px] muted">{t('adm.org.noHead')}</span>}</Stat>
                  <Stat label={t('adm.org.people')}><b className="text-[18px] num">{d.people}</b></Stat>
                  <Stat label={t('adm.org.subUnits')}><b className="text-[18px] num">{d.children}</b></Stat>
                  <Stat label={t('adm.org.documents')}><b className="text-[18px] num">{d.documents}</b></Stat>
                </div>
                <h4 className="text-[12px] font-bold muted mt-5 mb-2">{t('adm.org.members')}</h4>
                {d.members.length === 0 ? <p className="text-[13px] muted">{t('adm.org.noMembers')}</p> : (
                  <ul className="grid sm:grid-cols-2 gap-2" data-testid="unit-members">
                    {d.members.map((m) => (
                      <li key={m.id} className="flex items-center gap-3 p-2 rounded-lg border border-[var(--border)] min-w-0">
                        <Avatar name={L(m.nameEn, m.nameAr)} seed={m.id} size="sm" />
                        <div className="min-w-0"><div className="text-[13px] font-semibold truncate">{L(m.nameEn, m.nameAr)}</div><div className="text-[11.5px] muted truncate">{L(m.jobTitleEn, m.jobTitleAr)}</div></div>
                      </li>
                    ))}
                  </ul>
                )}
                {d.people > d.members.length && <p className="text-[12px] muted mt-2">{t('adm.org.moreMembers', { n: d.people - d.members.length })}</p>}
              </>
            )}
          </div>
        </div>
      )}
      {editing && <UnitModal units={list.data ?? []} unit={editing.unit} parentId={editing.parentId} move={editing.move}
        onClose={() => setEditing(null)} onSaved={(id) => { setSelected(id); void refresh(); }} />}
      {d && <ConfirmModal open={confirm === 'delete'} danger busy={busy} title={t('adm.deleteT', { name: L(d.unit.nameEn, d.unit.nameAr) })} body={t('adm.org.deleteD')} confirmLabel={t('common.delete')}
        onClose={() => setConfirm(null)} onConfirm={() => void act(async () => { await request(`/adm/org-units/${d.unit.id}`, { method: 'DELETE', ifMatch: etag(d.unit.version) }); setSelected(null); }, t('adm.deleted'))} />}
      {d && <ConfirmModal open={confirm === 'deactivate'} busy={busy} title={t('adm.org.deactivateT', { name: L(d.unit.nameEn, d.unit.nameAr) })} body={t('adm.org.deactivateD')} confirmLabel={t('adm.deactivate')}
        onClose={() => setConfirm(null)} onConfirm={() => void act(() => request(`/adm/org-units/${d.unit.id}/deactivate`, { method: 'POST', ifMatch: etag(d.unit.version) }), t('adm.deactivated'))} />}
    </Card>
  );
}

function UnitModal({ units, unit, parentId, move, onClose, onSaved }: {
  units: OrgUnitDto[]; unit: OrgUnitDto | null; parentId: string | null; move?: boolean; onClose: () => void; onSaved: (id: string) => void;
}) {
  const { t } = useTranslation();
  const L = useBilingual();
  const err = useErrText();
  const onError = useApiErrorToast();
  const [form, setForm] = useState<SaveOrgUnitRequest>({ code: unit?.code ?? '', nameEn: unit?.nameEn ?? '', nameAr: unit?.nameAr ?? '', parentId, headUserId: unit?.headUserId ?? null });
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const blocked = unit ? descendants(units, unit.id) : new Set<string>();
  const parents = flatten(units).filter((r) => !blocked.has(r.unit.id) && r.unit.active);

  const save = async () => {
    const e: Record<string, string> = {};
    if (!/^[A-Z0-9]{2,10}$/.test(form.code)) e.code = 'code_format';
    if (!form.nameEn.trim()) e.nameEn = 'required';
    if (!form.nameAr.trim()) e.nameAr = 'required';
    setErrors(e);
    if (Object.keys(e).length) return;
    setBusy(true);
    try {
      const body = { ...form, nameEn: form.nameEn.trim(), nameAr: form.nameAr.trim() };
      const saved = unit ? (await api.put<OrgUnitDto>(`/adm/org-units/${unit.id}`, body, etag(unit.version))).data : await api.post<OrgUnitDto>('/adm/org-units', body);
      toast.success(move ? t('adm.org.moved') : t('adm.saved'));
      onSaved(saved.id);
      onClose();
    } catch (ex) {
      const fe = fieldErrorsOf(ex);
      if (fe) setErrors(fe); else onError(ex);
    } finally { setBusy(false); }
  };

  return (
    <Modal open onOpenChange={(o) => !o && onClose()} size={move ? 'md' : 'lg'} closeLabel={t('hdr.close')}
      title={move ? t('adm.org.moveT', { name: L(unit?.nameEn, unit?.nameAr) }) : unit ? t('adm.org.editUnit') : t('adm.org.addUnit')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button><Button variant="primary" loading={busy} onClick={() => void save()} data-testid="unit-save">{move ? t('adm.org.move') : t('common.save')}</Button></>}>
      <div className="grid sm:grid-cols-2 gap-4">
        {!move && <>
          <Field label={t('adm.code')} required help={unit ? t('adm.codeFixed') : t('adm.codeHelp')} error={err(errors.code)}>{(id, d) => (
            <Input id={id} aria-describedby={d} dir="ltr" value={form.code} disabled={!!unit} invalid={!!errors.code} onChange={(e) => setForm({ ...form, code: e.target.value.toUpperCase() })} data-testid="unit-code" />
          )}</Field>
          <Field label={t('adm.org.head')} help={t('adm.org.headHelp')}>{(id) => <PersonPicker id={id} value={form.headUserId} onChange={(v) => setForm({ ...form, headUserId: v })} />}</Field>
          <NameFields en={form.nameEn} ar={form.nameAr} onEn={(v) => setForm({ ...form, nameEn: v })} onAr={(v) => setForm({ ...form, nameAr: v })} errors={{ en: err(errors.nameEn), ar: err(errors.nameAr) }} testId="unit-name" />
        </>}
        <div className={cn(!move && 'sm:col-span-2')}>
          <Field label={t('adm.org.parent')} error={err(errors.parentId)}>{(id, d) => (
            <Select id={id} aria-describedby={d} value={form.parentId ?? ''} onChange={(e) => setForm({ ...form, parentId: e.target.value || null })} data-testid="unit-parent"
              options={[{ value: '', label: t('adm.org.topLevel') }, ...parents.map((r) => ({ value: r.unit.id, label: `${' '.repeat(r.depth)}${L(r.unit.nameEn, r.unit.nameAr)}` }))]} />
          )}</Field>
        </div>
      </div>
    </Modal>
  );
}

/* ---------- Locations & job titles ---------- */

/** Delete with confirmation; a 409 in_use shows the server's explanation. */
function useDelete() {
  const { t } = useTranslation();
  const onError = useApiErrorToast();
  const refresh = useRefresh();
  const [target, setTarget] = useState<{ path: string; version: number; name: string } | null>(null);
  const [busy, setBusy] = useState(false);
  const run = async () => {
    if (!target) return;
    setBusy(true);
    try { await request(target.path, { method: 'DELETE', ifMatch: etag(target.version) }); toast.success(t('adm.deleted')); await refresh(); } catch (e) { onError(e); } finally { setBusy(false); setTarget(null); }
  };
  return {
    ask: (path: string, version: number, name: string) => setTarget({ path, version, name }),
    modal: <ConfirmModal open={!!target} danger busy={busy} title={t('adm.deleteT', { name: target?.name ?? '' })} body={t('adm.deleteD')} confirmLabel={t('common.delete')} onClose={() => setTarget(null)} onConfirm={() => void run()} />,
  };
}

function LocationsSection() {
  const { t } = useTranslation();
  const L = useBilingual();
  const list = useApiQuery<LocationDto[]>(['adm', 'locations'], '/adm/locations');
  const [editing, setEditing] = useState<LocationDto | 'new' | null>(null);
  const del = useDelete();
  return (
    <Card data-testid="locations-section">
      <CardHeader title={t('adm.org.s.locations')} subtitle={t('adm.org.locationsSub')} icon={<MapPin />} count={list.data?.length}
        actions={<Button size="sm" variant="primary" icon={<Plus />} onClick={() => setEditing('new')} data-testid="location-add">{t('adm.org.add.location')}</Button>} />
      {list.isPending ? <TableSkeleton rows={5} cols={5} /> : list.error ? <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /> : list.data!.length === 0 ? <ScreenState kind="empty" title={t('adm.org.noLocations')} /> : (
        <div className="tbl-wrap">
          <table className="tbl">
            <caption className="sr-only">{t('adm.org.s.locations')}</caption>
            <thead><tr><th>{t('adm.name')}</th><th>{t('adm.org.city')}</th><th>{t('adm.org.timeZone')}</th><th>{t('adm.org.people')}</th><th>{t('adm.source')}</th><th><span className="sr-only">{t('common.actions')}</span></th></tr></thead>
            <tbody>
              {list.data!.map((l) => (
                <tr key={l.id}>
                  <td className="strong">{L(l.nameEn, l.nameAr)}</td>
                  <td>{[l.city, l.country].filter(Boolean).join(' · ') || '—'}</td>
                  <td><span dir="ltr">{l.timeZone ?? '—'}</span></td>
                  <td className="num">{l.people}</td>
                  <td><Tag>{t(`adm.source.${l.source}`)}</Tag></td>
                  <td className="text-end whitespace-nowrap">
                    <IconButton label={t('common.edit')} onClick={() => setEditing(l)}><PenLine /></IconButton>
                    <IconButton tone="danger" label={t('common.delete')} onClick={() => del.ask(`/adm/locations/${l.id}`, l.version, L(l.nameEn, l.nameAr))}><Trash2 /></IconButton>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {editing && <NamedModal kind="location" item={editing === 'new' ? null : editing} onClose={() => setEditing(null)} />}
      {del.modal}
    </Card>
  );
}

function TitlesSection() {
  const { t } = useTranslation();
  const L = useBilingual();
  const list = useApiQuery<JobTitleDto[]>(['adm', 'job-titles'], '/adm/job-titles');
  const [editing, setEditing] = useState<JobTitleDto | 'new' | null>(null);
  const del = useDelete();
  return (
    <Card data-testid="titles-section">
      <CardHeader title={t('adm.org.s.titles')} subtitle={t('adm.org.titlesSub')} icon={<Briefcase />} count={list.data?.length}
        actions={<Button size="sm" variant="primary" icon={<Plus />} onClick={() => setEditing('new')} data-testid="title-add">{t('adm.org.add.title')}</Button>} />
      {list.isPending ? <TableSkeleton rows={5} cols={3} /> : list.error ? <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /> : list.data!.length === 0 ? <ScreenState kind="empty" title={t('adm.org.noTitles')} /> : (
        <div className="tbl-wrap">
          <table className="tbl">
            <caption className="sr-only">{t('adm.org.s.titles')}</caption>
            <thead><tr><th>{t('adm.name')}</th><th>{t('adm.org.people')}</th><th>{t('adm.source')}</th><th><span className="sr-only">{t('common.actions')}</span></th></tr></thead>
            <tbody>
              {list.data!.map((j) => (
                <tr key={j.id}>
                  <td className="strong">{L(j.nameEn, j.nameAr)}</td>
                  <td className="num">{j.people}</td>
                  <td><Tag>{t(`adm.source.${j.source}`)}</Tag></td>
                  <td className="text-end whitespace-nowrap">
                    <IconButton label={t('common.edit')} onClick={() => setEditing(j)}><PenLine /></IconButton>
                    <IconButton tone="danger" label={t('common.delete')} onClick={() => del.ask(`/adm/job-titles/${j.id}`, j.version, L(j.nameEn, j.nameAr))}><Trash2 /></IconButton>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {editing && <NamedModal kind="title" item={editing === 'new' ? null : editing} onClose={() => setEditing(null)} />}
      {del.modal}
    </Card>
  );
}

function NamedModal({ kind, item, onClose }: { kind: 'location' | 'title'; item: LocationDto | JobTitleDto | null; onClose: () => void }) {
  const { t } = useTranslation();
  const err = useErrText();
  const onError = useApiErrorToast();
  const refresh = useRefresh();
  const loc = item && 'city' in item ? item : null;
  const [form, setForm] = useState({ nameEn: item?.nameEn ?? '', nameAr: item?.nameAr ?? '', city: loc?.city ?? '', country: loc?.country ?? '', timeZone: loc?.timeZone ?? '' });
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const base = kind === 'location' ? '/adm/locations' : '/adm/job-titles';

  const save = async () => {
    const e: Record<string, string> = {};
    if (!form.nameEn.trim()) e.nameEn = 'required';
    if (!form.nameAr.trim()) e.nameAr = 'required';
    setErrors(e);
    if (Object.keys(e).length) return;
    setBusy(true);
    const body = kind === 'location'
      ? { nameEn: form.nameEn.trim(), nameAr: form.nameAr.trim(), city: form.city.trim() || null, country: form.country.trim() || null, timeZone: form.timeZone.trim() || null }
      : { nameEn: form.nameEn.trim(), nameAr: form.nameAr.trim() };
    try {
      if (item) await api.put(`${base}/${item.id}`, body, etag(item.version)); else await api.post(base, body);
      toast.success(t('adm.saved'));
      await refresh();
      onClose();
    } catch (ex) { const fe = fieldErrorsOf(ex); if (fe) setErrors(fe); else onError(ex); } finally { setBusy(false); }
  };

  return (
    <Modal open onOpenChange={(o) => !o && onClose()} closeLabel={t('hdr.close')} size="lg"
      title={t(item ? `adm.org.edit.${kind}` : `adm.org.add.${kind}`)}
      footer={<><Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button><Button variant="primary" loading={busy} onClick={() => void save()} data-testid="named-save">{t('common.save')}</Button></>}>
      <div className="grid sm:grid-cols-2 gap-4">
        <NameFields en={form.nameEn} ar={form.nameAr} onEn={(v) => setForm({ ...form, nameEn: v })} onAr={(v) => setForm({ ...form, nameAr: v })} errors={{ en: err(errors.nameEn), ar: err(errors.nameAr) }} testId="named" />
        {kind === 'location' && <>
          <Field label={t('adm.org.city')}>{(id) => <Input id={id} value={form.city} onChange={(e) => setForm({ ...form, city: e.target.value })} />}</Field>
          <Field label={t('adm.org.country')}>{(id) => <Input id={id} value={form.country} onChange={(e) => setForm({ ...form, country: e.target.value })} />}</Field>
          <Field label={t('adm.org.timeZone')} help={t('adm.org.timeZoneHelp')} error={err(errors.timeZone)}>{(id, d) => (
            <Input id={id} aria-describedby={d} dir="ltr" value={form.timeZone} placeholder="Asia/Riyadh" onChange={(e) => setForm({ ...form, timeZone: e.target.value })} />
          )}</Field>
        </>}
      </div>
    </Modal>
  );
}

/* ---------- Groups ---------- */

function GroupsSection() {
  const { t } = useTranslation();
  const L = useBilingual();
  const list = useApiQuery<GroupDto[]>(['adm', 'groups'], '/adm/groups');
  const [editing, setEditing] = useState<GroupDto | 'new' | null>(null);
  const [open, setOpen] = useState<GroupDto | null>(null);
  const del = useDelete();
  return (
    <Card data-testid="groups-section">
      <CardHeader title={t('adm.org.s.groups')} subtitle={t('adm.org.groupsSub')} icon={<UsersRound />} count={list.data?.length}
        actions={<Button size="sm" variant="primary" icon={<Plus />} onClick={() => setEditing('new')} data-testid="group-add">{t('adm.org.addGroup')}</Button>} />
      {list.isPending ? <TableSkeleton rows={5} cols={4} /> : list.error ? <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /> : list.data!.length === 0 ? <ScreenState kind="empty" title={t('adm.org.noGroups')} /> : (
        <div className="tbl-wrap">
          <table className="tbl">
            <caption className="sr-only">{t('adm.org.s.groups')}</caption>
            <thead><tr><th>{t('adm.name')}</th><th>{t('adm.org.kind')}</th><th>{t('adm.org.members')}</th><th>{t('adm.source')}</th><th><span className="sr-only">{t('common.actions')}</span></th></tr></thead>
            <tbody>
              {list.data!.map((g) => (
                <tr key={g.id}>
                  <td className="strong">{L(g.nameEn, g.nameAr)}</td>
                  <td><Chip tone={g.kind === 'dynamic' ? 'violet' : 'sky'}>{t(`adm.org.kind.${g.kind}`)}</Chip></td>
                  <td className="num">{g.members}</td>
                  <td><Tag>{t(`adm.source.${g.source}`)}</Tag></td>
                  <td className="text-end whitespace-nowrap">
                    <IconButton label={t('adm.org.viewMembers')} onClick={() => setOpen(g)}><Users /></IconButton>
                    <IconButton label={t('common.edit')} onClick={() => setEditing(g)}><PenLine /></IconButton>
                    <IconButton tone="danger" label={t('common.delete')} onClick={() => del.ask(`/adm/groups/${g.id}`, g.version, L(g.nameEn, g.nameAr))}><Trash2 /></IconButton>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {editing && <GroupModal group={editing === 'new' ? null : editing} onClose={() => setEditing(null)} />}
      <GroupDrawer group={open} onClose={() => setOpen(null)} />
      {del.modal}
    </Card>
  );
}

function GroupModal({ group, onClose }: { group: GroupDto | null; onClose: () => void }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const err = useErrText();
  const onError = useApiErrorToast();
  const refresh = useRefresh();
  const units = useApiQuery<OrgUnitDto[]>(['adm', 'org-units', false], '/adm/org-units');
  const [form, setForm] = useState({
    nameEn: group?.nameEn ?? '', nameAr: group?.nameAr ?? '', kind: group?.kind ?? ('static' as GroupDto['kind']),
    units: group?.rule?.orgUnitCodes ?? [], employment: group?.rule?.employmentTypes ?? [],
  });
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const toggle = (arr: string[], v: string, on: boolean) => (on ? [...arr, v] : arr.filter((x) => x !== v));

  const save = async () => {
    const e: Record<string, string> = {};
    if (!form.nameEn.trim()) e.nameEn = 'required';
    if (!form.nameAr.trim()) e.nameAr = 'required';
    if (form.kind === 'dynamic' && form.units.length + form.employment.length === 0) e.rule = 'rule_empty';
    setErrors(e);
    if (Object.keys(e).length) return;
    setBusy(true);
    const body = {
      nameEn: form.nameEn.trim(), nameAr: form.nameAr.trim(), kind: form.kind,
      rule: form.kind === 'dynamic' ? { orgUnitCodes: form.units, locationIds: null, jobTitles: null, employmentTypes: form.employment } : null,
    };
    try {
      if (group) await api.put(`/adm/groups/${group.id}`, body, etag(group.version)); else await api.post('/adm/groups', body);
      toast.success(t('adm.saved'));
      await refresh();
      onClose();
    } catch (ex) { const fe = fieldErrorsOf(ex); if (fe) setErrors(fe); else onError(ex); } finally { setBusy(false); }
  };

  return (
    <Modal open onOpenChange={(o) => !o && onClose()} closeLabel={t('hdr.close')} size="lg" title={group ? t('adm.org.editGroup') : t('adm.org.addGroup')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button><Button variant="primary" loading={busy} onClick={() => void save()} data-testid="group-save">{t('common.save')}</Button></>}>
      <div className="grid sm:grid-cols-2 gap-4">
        <NameFields en={form.nameEn} ar={form.nameAr} onEn={(v) => setForm({ ...form, nameEn: v })} onAr={(v) => setForm({ ...form, nameAr: v })} errors={{ en: err(errors.nameEn), ar: err(errors.nameAr) }} testId="group-name" />
      </div>
      <div className="mt-4">
        <RadioCards name="group-kind" label={t('adm.org.kind')} value={form.kind} columns={2} onChange={(v) => setForm({ ...form, kind: v as GroupDto['kind'] })}
          options={(['static', 'dynamic'] as const).map((k) => ({ value: k, title: t(`adm.org.kind.${k}`), description: t(`adm.org.kind.${k}D`) }))} />
      </div>
      {form.kind === 'dynamic' && (
        <div className="mt-4 grid sm:grid-cols-2 gap-4">
          <fieldset>
            <legend className="label mb-2">{t('adm.org.ruleUnits')}</legend>
            <div className="flex flex-col gap-1 max-h-56 overflow-y-auto p-2 rounded-lg border border-[var(--border)]">
              {(units.data ?? []).map((u) => <Checkbox key={u.id} label={L(u.nameEn, u.nameAr)} checked={form.units.includes(u.code)} onChange={(e) => setForm({ ...form, units: toggle(form.units, u.code, e.target.checked) })} />)}
            </div>
          </fieldset>
          <fieldset>
            <legend className="label mb-2">{t('adm.org.ruleEmployment')}</legend>
            <div className="flex flex-col gap-2">
              {EMPLOYMENT.map((v) => <Checkbox key={v} label={t(`uimp.rules.et.${v}`)} checked={form.employment.includes(v)} onChange={(e) => setForm({ ...form, employment: toggle(form.employment, v, e.target.checked) })} />)}
            </div>
            <p className="help mt-3">{t('adm.org.ruleHelp')}</p>
          </fieldset>
          {errors.rule && <p className="err sm:col-span-2" role="alert">{err(errors.rule)}</p>}
        </div>
      )}
    </Modal>
  );
}

function GroupDrawer({ group, onClose }: { group: GroupDto | null; onClose: () => void }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const onError = useApiErrorToast();
  const qc = useQueryClient();
  const detail = useApiQuery<GroupDetailDto>(['adm', 'group', group?.id], `/adm/groups/${group?.id}`, { enabled: !!group });
  const [adding, setAdding] = useState<string | null>(null);
  const g = detail.data?.group;
  const change = async (body: { add?: string[]; remove?: string[] }) => {
    if (!g) return;
    try {
      await request(`/adm/groups/${g.id}/members`, { method: 'POST', body, ifMatch: etag(g.version) });
      setAdding(null);
      toast.success(t('adm.saved'));
      await qc.invalidateQueries({ queryKey: ['adm'] });
    } catch (e) { onError(e); }
  };
  return (
    <Drawer open={!!group} onOpenChange={(o) => !o && onClose()} closeLabel={t('hdr.close')} title={group ? L(group.nameEn, group.nameAr) : ''}
      footer={<Button variant="primary" onClick={onClose}>{t('hdr.close')}</Button>}>
      {detail.isPending ? <TableSkeleton rows={5} cols={2} /> : detail.error ? <ScreenState kind="error" traceId={detail.error.traceId} onRetry={() => void detail.refetch()} /> : g && (
        <div className="flex flex-col gap-4" data-testid="group-drawer">
          <div className="flex gap-2 items-center flex-wrap"><Chip tone={g.kind === 'dynamic' ? 'violet' : 'sky'}>{t(`adm.org.kind.${g.kind}`)}</Chip><span className="text-[13px] muted">{t('adm.org.memberCount', { count: g.members })}</span></div>
          {g.kind === 'dynamic' ? <p className="help flex gap-2"><BadgeCheck className="w-4 h-4 shrink-0" aria-hidden />{t('adm.org.dynamicNote')}</p> : (
            <div className="flex gap-2 items-end">
              <div className="flex-1"><Field label={t('adm.org.addMember')}>{(id) => <PersonPicker id={id} value={adding} onChange={setAdding} />}</Field></div>
              <Button icon={<UserPlus />} disabled={!adding} onClick={() => adding && void change({ add: [adding] })} data-testid="member-add">{t('adm.add')}</Button>
            </div>
          )}
          <ul className="flex flex-col gap-2">
            {detail.data!.members.map((m) => (
              <li key={m.id} className="flex items-center gap-3 p-2 rounded-lg border border-[var(--border)]">
                <Avatar name={L(m.nameEn, m.nameAr)} seed={m.id} size="sm" />
                <div className="flex-1 min-w-0"><div className="text-[13px] font-semibold truncate">{L(m.nameEn, m.nameAr)}</div><div className="text-[11.5px] muted truncate">{L(m.jobTitleEn, m.jobTitleAr)}</div></div>
                {g.kind === 'static' && <IconButton tone="danger" label={t('adm.org.removeMember', { name: L(m.nameEn, m.nameAr) })} onClick={() => void change({ remove: [m.id] })}><UserMinus /></IconButton>}
              </li>
            ))}
          </ul>
          {detail.data!.members.length === 0 && <p className="text-[13px] muted">{t('adm.org.noMembers')}</p>}
        </div>
      )}
    </Drawer>
  );
}
