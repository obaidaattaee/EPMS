import { useEffect, useMemo, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { ChevronDown, ChevronRight, Clock, Plus, RotateCcw, Scale, Search, Shield, ShieldPlus, Trash2 } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { perm } from '@epms/permissions';
import {
  Button, Callout, Card, CardHeader, Chip, Field, Input, Modal, PillTabs, ScreenState, Select, Switch, TableSkeleton, Textarea, Tooltip, toast, cn,
} from '@epms/ui';
import { Page } from '../../../pages/system';
import { useSession } from '../../../lib/session';
import { SCOPE_ORDER, useApiErrorToast, useBilingual } from '../lib';
import type { PermissionCatalogueDto, RoleChangePreview, RoleDto, RoleTemplateDto, SodPolicyDto } from '../types';

type Grants = Record<string, string>;

/** A newly granted permission starts at its narrowest scope. */
const NARROWEST_FIRST = [...SCOPE_ORDER].reverse();

function sameGrants(a: Grants, b: Grants) {
  const ka = Object.keys(a);
  return ka.length === Object.keys(b).length && ka.every((k) => a[k] === b[k]);
}

export function RolesPage() {
  const { t } = useTranslation();
  const [tab, setTab] = useState('roles');
  const [creating, setCreating] = useState(false);
  const roles = useApiQuery<RoleDto[]>(['iam', 'roles'], '/iam/roles');
  const cat = useApiQuery<PermissionCatalogueDto>(['iam', 'permissions'], '/iam/permissions', { staleTime: 600_000 });
  const [selected, setSelected] = useState<string | null>(null);
  const sorted = useMemo(() => [...(roles.data ?? [])].sort((a, b) => a.sortOrder - b.sortOrder || a.nameEn.localeCompare(b.nameEn)), [roles.data]);
  useEffect(() => { if (!selected && sorted[0]) setSelected(sorted[0].id); }, [selected, sorted]);

  const loading = roles.isPending || cat.isPending;
  const error = roles.error ?? cat.error;

  return (
    <Page title={t('roles.title')} subtitle={t('roles.sub')} actions={<>
      <PillTabs label={t('roles.title')} value={tab} onChange={setTab} items={[{ id: 'roles', label: t('roles.tab.roles') }, { id: 'compare', label: t('roles.tab.compare') }]} />
      <Button variant="primary" icon={<Plus />} onClick={() => setCreating(true)} data-testid="new-role">{t('roles.new')}</Button>
    </>}>
      {loading ? <Card><TableSkeleton rows={8} cols={3} /></Card> : error ? <Card><ScreenState kind="error" traceId={error.traceId} onRetry={() => { void roles.refetch(); void cat.refetch(); }} /></Card> : tab === 'roles' ? (
        <div className="flex flex-col gap-4">
          <div className="grid lg:grid-cols-[300px_1fr] gap-4">
            <RoleList roles={sorted} selected={selected} onSelect={setSelected} />
            {selected && sorted.find((r) => r.id === selected) && (
              <RoleEditor key={selected} role={sorted.find((r) => r.id === selected)!} catalogue={cat.data!} onDeleted={() => setSelected(null)} />
            )}
          </div>
          <div className="grid md:grid-cols-2 gap-4">
            <SodCard />
            <Card className="card-b flex flex-col gap-3">
              <div className="flex items-center gap-3"><span className="tile t-amber"><Clock className="ic" aria-hidden /></span><div><div className="card-title">{t('roles.elevated.t')}</div><div className="card-sub">{t('roles.elevated.d')}</div></div></div>
              <ScreenState kind="empty" title={t('roles.elevated.empty')} description={t('roles.elevated.emptyD')} />
            </Card>
          </div>
        </div>
      ) : (
        <CompareMatrix roles={sorted} catalogue={cat.data!} />
      )}
      {creating && <NewRoleModal roles={sorted} onClose={() => setCreating(false)} onCreated={(id) => { setSelected(id); setTab('roles'); }} />}
    </Page>
  );
}

function RoleList({ roles, selected, onSelect }: { roles: RoleDto[]; selected: string | null; onSelect: (id: string) => void }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const [q, setQ] = useState('');
  const match = (r: RoleDto) => !q || `${r.nameEn} ${r.nameAr}`.toLowerCase().includes(q.toLowerCase());
  const groups = [
    { key: 'tpl', label: t('roles.templates'), items: roles.filter((r) => r.isTemplateBased && match(r)) },
    { key: 'custom', label: t('roles.customs'), items: roles.filter((r) => !r.isTemplateBased && match(r)) },
  ];
  return (
    <Card className="self-start">
      <div className="toolbar"><label className="search-box !w-full"><Search className="ic" aria-hidden /><input value={q} onChange={(e) => setQ(e.target.value)} placeholder={t('roles.findRole')} aria-label={t('roles.findRole')} /></label></div>
      <nav aria-label={t('roles.tab.roles')}>
        {groups.filter((g) => g.items.length).map((g) => (
          <div key={g.key}>
            <div className="nav-group !text-[var(--muted)] !px-4">{g.label}</div>
            <ul>
              {g.items.map((r) => (
                <li key={r.id}>
                  <button type="button" onClick={() => onSelect(r.id)} aria-current={selected === r.id ? 'true' : undefined} data-role={r.key}
                    className={cn('w-full text-start flex items-center gap-3 px-4 py-2.5 border-s-[3px]', selected === r.id ? 'bg-[var(--feature)] border-[var(--green-dark)]' : 'border-transparent hover:bg-[var(--surface-2)]')}>
                    <span className={cn('tile sm', r.isTemplateBased ? 't-slate' : 't-green')}>{r.isTemplateBased ? <Shield className="ic" aria-hidden /> : <ShieldPlus className="ic" aria-hidden />}</span>
                    <span className="flex-1 min-w-0">
                      <span className="block font-semibold text-[13.5px] truncate">{L(r.nameEn, r.nameAr)}</span>
                      <span className="block text-[11.5px] muted">{t('roles.countLine', { users: r.userCount, perms: Object.keys(r.permissions).length })}</span>
                    </span>
                  </button>
                </li>
              ))}
            </ul>
          </div>
        ))}
      </nav>
    </Card>
  );
}

function RoleEditor({ role, catalogue, onDeleted }: { role: RoleDto; catalogue: PermissionCatalogueDto; onDeleted: () => void }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [grants, setGrants] = useState<Grants>(role.permissions);
  const [names, setNames] = useState({ nameEn: role.nameEn, nameAr: role.nameAr });
  const [pq, setPq] = useState('');
  const [open, setOpen] = useState<Record<string, boolean>>({});
  const [preview, setPreview] = useState<RoleChangePreview | null>(null);
  const [busy, setBusy] = useState(false);
  const [confirmDelete, setConfirmDelete] = useState(false);
  const dirty = !sameGrants(grants, role.permissions) || names.nameEn !== role.nameEn || names.nameAr !== role.nameAr;
  const scopeLabel = (s: string) => { const l = catalogue.scopeLabels[s]; return l ? L(l[0], l[1]) : s; };
  const refresh = () => qc.invalidateQueries({ queryKey: ['iam', 'roles'] });

  const match = (key: string) => {
    if (!pq) return true;
    const p = catalogue.permissions.find((x) => x.key === key)!;
    return `${p.key} ${p.labelEn} ${p.labelAr}`.toLowerCase().includes(pq.toLowerCase());
  };
  const toggle = (key: string, scopes: string[]) => {
    const next = { ...grants };
    if (next[key]) delete next[key];
    else next[key] = NARROWEST_FIRST.find((s) => scopes.includes(s)) ?? scopes[0] ?? 'all'; // least privilege first
    setGrants(next);
  };

  const review = async () => {
    setBusy(true);
    try { setPreview(await api.post<RoleChangePreview>(`/iam/roles/${role.id}/preview`, grants)); } catch (e) { onError(e); } finally { setBusy(false); }
  };
  const save = async () => {
    setBusy(true);
    try {
      await api.put(`/iam/roles/${role.id}`, { nameEn: names.nameEn.trim(), nameAr: names.nameAr.trim(), descriptionEn: role.descriptionEn, descriptionAr: role.descriptionAr, permissions: grants });
      toast.success(t('iam.saved'));
      setPreview(null);
      await refresh();
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  const reset = async () => {
    setBusy(true);
    try { await api.post(`/iam/roles/${role.id}/reset-to-template`); toast.success(t('roles.resetDone')); await refresh(); } catch (e) { onError(e); } finally { setBusy(false); }
  };
  const remove = async () => {
    setBusy(true);
    try { await api.delete(`/iam/roles/${role.id}`); toast.success(t('roles.deleted')); setConfirmDelete(false); onDeleted(); await refresh(); } catch (e) { onError(e); } finally { setBusy(false); }
  };

  const total = catalogue.permissions.length;
  return (
    <Card className="min-w-0" data-testid="role-editor">
      <CardHeader
        icon={role.isTemplateBased ? <Shield /> : <ShieldPlus />}
        title={<span className="flex items-center gap-2 flex-wrap">{L(role.nameEn, role.nameAr)}<Chip tone={role.isTemplateBased ? 'grey' : 'green'} dot={false}>{role.isTemplateBased ? t('iam.template') : t('iam.custom')}</Chip>{role.differsFromTemplate && <Chip tone="amber" dot={false}>{t('roles.differs')}</Chip>}</span>}
        subtitle={role.isTemplateBased ? t('roles.templateNote') : t('roles.customNote')}
        actions={<div className="flex gap-2 flex-wrap">
          <span className="tag self-center">{t('roles.users', { n: role.userCount })}</span>
          {role.isTemplateBased && role.differsFromTemplate && <Button size="sm" icon={<RotateCcw />} loading={busy} onClick={() => void reset()}>{t('roles.reset')}</Button>}
          {!role.isTemplateBased && <Button size="sm" variant="ghost" icon={<Trash2 />} disabled={role.userCount > 0} onClick={() => setConfirmDelete(true)}>{t('roles.delete')}</Button>}
          <Button size="sm" variant="primary" disabled={!dirty || !names.nameEn.trim() || !names.nameAr.trim()} loading={busy} onClick={() => void review()} data-testid="role-save">{t('roles.saveRole')}</Button>
        </div>}
      />
      <div className="card-b grid sm:grid-cols-2 gap-4">
        <Field label={t('roles.nameEn')} required>{(id) => <Input id={id} dir="ltr" value={names.nameEn} onChange={(e) => setNames({ ...names, nameEn: e.target.value })} />}</Field>
        <Field label={t('roles.nameAr')} required>{(id) => <Input id={id} dir="rtl" value={names.nameAr} onChange={(e) => setNames({ ...names, nameAr: e.target.value })} />}</Field>
      </div>
      <div className="toolbar !border-t !border-b-0">
        <label className="search-box"><Search className="ic" aria-hidden /><input value={pq} onChange={(e) => setPq(e.target.value)} placeholder={t('roles.findPerm')} aria-label={t('roles.findPerm')} /></label>
        <div className="flex-1" />
        <span className="text-[12.5px] muted" data-testid="granted-count">{t('roles.granted', { n: Object.keys(grants).length, total })}</span>
      </div>
      <div className="flex flex-col">
        {catalogue.groups.map((g) => {
          const perms = catalogue.permissions.filter((p) => p.group === g.key);
          const shown = perms.filter((p) => match(p.key));
          if (!shown.length) return null;
          const count = perms.filter((p) => grants[p.key]).length;
          const isOpen = open[g.key] ?? !!pq;
          return (
            <div key={g.key} className="border-t border-[var(--border)]">
              <button type="button" className="w-full flex items-center gap-3 px-5 py-3 text-start" aria-expanded={isOpen} onClick={() => setOpen({ ...open, [g.key]: !isOpen })}>
                {isOpen ? <ChevronDown className="ic muted" aria-hidden /> : <ChevronRight className="ic muted flip-rtl" aria-hidden />}
                <span className="font-semibold flex-1">{L(g.labelEn, g.labelAr)}</span>
                <Chip tone={count ? 'green' : 'grey'} dot={false}>{`${count} / ${perms.length}`}</Chip>
              </button>
              {isOpen && shown.map((p) => {
                const on = !!grants[p.key];
                const cid = `perm-${role.id}-${p.key}`;
                return (
                  <div key={p.key} className="flex items-center gap-3 px-5 py-2.5 ps-12 border-t border-[var(--border-soft)] flex-wrap">
                    <input type="checkbox" className="check" id={cid} checked={on} onChange={() => toggle(p.key, p.scopes)} data-perm={p.key} />
                    <label htmlFor={cid} className="flex-1 min-w-[200px]">
                      <span className="block text-[13.5px] font-medium">{L(p.labelEn, p.labelAr)}</span>
                      <span className="block text-[11.5px] muted mono" dir="ltr">{p.key}</span>
                    </label>
                    {p.scopes.length > 1 && (
                      <Select aria-label={`${L(p.labelEn, p.labelAr)} · ${t('users.perms.scope')}`} disabled={!on} className="input-sm !w-auto min-w-[150px]"
                        value={grants[p.key] ?? p.scopes[0]} onChange={(e) => setGrants({ ...grants, [p.key]: e.target.value })}
                        options={p.scopes.map((s) => ({ value: s, label: scopeLabel(s) }))} />
                    )}
                  </div>
                );
              })}
            </div>
          );
        })}
      </div>

      <Modal open={!!preview} onOpenChange={(o) => !o && setPreview(null)} closeLabel={t('hdr.close')} title={t('roles.preview.title')} size="lg"
        description={preview ? t('roles.preview.affected', { n: preview.usersAffected }) : undefined}
        footer={<><Button variant="ghost" onClick={() => setPreview(null)}>{t('iam.cancel')}</Button><Button variant="primary" loading={busy} onClick={() => void save()} data-testid="role-confirm">{t('roles.preview.confirm')}</Button></>}>
        {preview && (preview.changes.length === 0 ? <p className="muted">{t('roles.preview.none')}</p> : (
          <ul className="flex flex-col gap-2" data-testid="role-diff">
            {preview.changes.map((c) => {
              const p = catalogue.permissions.find((x) => x.key === c.permission);
              return (
                <li key={c.permission} className="flex items-center gap-2 flex-wrap text-[13.5px]">
                  <span className="font-medium flex-1 min-w-[200px]">{p ? L(p.labelEn, p.labelAr) : c.permission}</span>
                  {c.from ? <Chip tone="red" dot={false}><s>{scopeLabel(c.from)}</s></Chip> : <Chip tone="grey" dot={false}>{t('roles.none')}</Chip>}
                  <ChevronRight className="ic muted flip-rtl" aria-hidden />
                  {c.to ? <Chip tone="green" dot={false}>{scopeLabel(c.to)}</Chip> : <Chip tone="grey" dot={false}>{t('roles.none')}</Chip>}
                </li>
              );
            })}
          </ul>
        ))}
      </Modal>
      <Modal open={confirmDelete} onOpenChange={setConfirmDelete} closeLabel={t('hdr.close')} title={t('roles.delete')}
        description={t('roles.deleteConfirm', { name: L(role.nameEn, role.nameAr) })}
        footer={<><Button variant="ghost" onClick={() => setConfirmDelete(false)}>{t('iam.cancel')}</Button><Button variant="danger" loading={busy} onClick={() => void remove()}>{t('roles.delete')}</Button></>} />
    </Card>
  );
}

function NewRoleModal({ roles, onClose, onCreated }: { roles: RoleDto[]; onClose: () => void; onCreated: (id: string) => void }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const templates = useApiQuery<RoleTemplateDto[]>(['iam', 'role-templates'], '/iam/role-templates', { staleTime: 600_000 });
  const [form, setForm] = useState({ nameEn: '', nameAr: '', from: '' });
  const [busy, setBusy] = useState(false);
  const ok = form.nameEn.trim() && form.nameAr.trim();

  const create = async () => {
    setBusy(true);
    try {
      const [kind, ref] = form.from.split(':');
      const r = await api.post<RoleDto>('/iam/roles', {
        nameEn: form.nameEn.trim(), nameAr: form.nameAr.trim(), permissions: kind ? null : {},
        cloneFrom: kind === 'role' ? ref : null, cloneTemplate: kind === 'tpl' ? ref : null,
      });
      toast.success(t('roles.created'));
      await qc.invalidateQueries({ queryKey: ['iam', 'roles'] });
      onCreated(r.id);
      onClose();
    } catch (e) { onError(e); } finally { setBusy(false); }
  };

  return (
    <Modal open onOpenChange={(o) => !o && onClose()} closeLabel={t('hdr.close')} title={t('roles.new')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('iam.cancel')}</Button><Button variant="primary" disabled={!ok} loading={busy} onClick={() => void create()} data-testid="role-create">{t('common.create')}</Button></>}>
      <div className="flex flex-col gap-4">
        <Field label={t('roles.nameEn')} required>{(id) => <Input id={id} dir="ltr" value={form.nameEn} onChange={(e) => setForm({ ...form, nameEn: e.target.value })} data-testid="role-name-en" />}</Field>
        <Field label={t('roles.nameAr')} required>{(id) => <Input id={id} dir="rtl" value={form.nameAr} onChange={(e) => setForm({ ...form, nameAr: e.target.value })} data-testid="role-name-ar" />}</Field>
        <Field label={t('roles.startFrom')}>{(id) => (
          <Select id={id} value={form.from} onChange={(e) => setForm({ ...form, from: e.target.value })} data-testid="role-from" options={[
            { value: '', label: t('roles.blank') },
            ...(templates.data ?? []).map((tp) => ({ value: `tpl:${tp.key}`, label: `${t('iam.template')} · ${L(tp.nameEn, tp.nameAr)}` })),
            ...roles.filter((r) => !r.isTemplateBased).map((r) => ({ value: `role:${r.id}`, label: `${t('iam.custom')} · ${L(r.nameEn, r.nameAr)}` })),
          ]} />
        )}</Field>
      </div>
    </Modal>
  );
}

function CompareMatrix({ roles, catalogue }: { roles: RoleDto[]; catalogue: PermissionCatalogueDto }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const scopeLabel = (s: string) => { const l = catalogue.scopeLabels[s]; return l ? L(l[0], l[1]) : s; };
  return (
    <Card>
      <div className="tbl-wrap max-h-[70vh] overflow-auto" data-testid="role-matrix">
        <table className="tbl">
          <caption className="sr-only">{t('roles.matrixCaption')}</caption>
          <thead>
            <tr>
              <th className="sticky start-0 bg-[var(--surface)] z-[2]">{t('roles.permission')}</th>
              {roles.map((r) => <th key={r.id} className="text-center !whitespace-normal min-w-[96px]">{L(r.nameEn, r.nameAr)}</th>)}
            </tr>
          </thead>
          <tbody>
            {catalogue.groups.map((g) => (
              <MatrixGroup key={g.key} label={L(g.labelEn, g.labelAr)} span={roles.length + 1}>
                {catalogue.permissions.filter((p) => p.group === g.key).map((p) => (
                  <tr key={p.key}>
                    <th scope="row" className="sticky start-0 bg-[var(--surface)] font-medium text-start !normal-case !tracking-normal !text-[13px] !text-[var(--text)] !whitespace-normal min-w-[220px]">{L(p.labelEn, p.labelAr)}</th>
                    {roles.map((r) => {
                      const s = r.permissions[p.key];
                      return (
                        <td key={r.id} className="text-center">
                          {s ? (
                            <Tooltip content={`${L(r.nameEn, r.nameAr)} · ${L(p.labelEn, p.labelAr)} · ${scopeLabel(s)}`}>
                              <button type="button" className="chip chip-green nodot">{t(`scope.${s}`)}</button>
                            </Tooltip>
                          ) : <span className="muted" aria-label={t('roles.none')}>{'–'}</span>}
                        </td>
                      );
                    })}
                  </tr>
                ))}
              </MatrixGroup>
            ))}
          </tbody>
        </table>
      </div>
    </Card>
  );
}

function MatrixGroup({ label, span, children }: { label: string; span: number; children: React.ReactNode }) {
  return (
    <>
      <tr><th colSpan={span} scope="colgroup" className="text-start bg-[var(--surface-2)] !py-2 sticky start-0 !normal-case !tracking-normal !text-[12.5px]">{label}</th></tr>
      {children}
    </>
  );
}

function SodCard() {
  const { t, i18n } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const { can } = useSession();
  const sod = useApiQuery<SodPolicyDto>(['iam', 'sod'], '/iam/sod-policy');
  const [asking, setAsking] = useState(false);
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const editable = (sod.data?.canEdit ?? false) && can(perm('roles.manage'));

  const save = async (block: boolean) => {
    setBusy(true);
    try {
      await api.put('/iam/sod-policy', { blockSelfApproval: block, reason: block ? null : reason.trim(), confirm: !block });
      toast.success(t('iam.saved'));
      setAsking(false);
      setReason('');
      await qc.invalidateQueries({ queryKey: ['iam', 'sod'] });
    } catch (e) { onError(e); } finally { setBusy(false); }
  };

  return (
    <Card className="card-b flex flex-col gap-3" data-testid="sod-card">
      <div className="flex items-center gap-3"><span className="tile t-red"><Scale className="ic" aria-hidden /></span><div><div className="card-title">{t('sod.title')}</div><div className="card-sub">{t('sod.sub')}</div></div></div>
      {sod.data && (
        <>
          <Switch label={t('sod.switch')} checked={sod.data.blockSelfApproval} disabled={!editable || busy}
            onChange={(e) => (e.target.checked ? void save(true) : setAsking(true))} data-testid="sod-switch" />
          {!sod.data.blockSelfApproval && (
            <Callout className="!border-s-[var(--danger)]"><span role="status">{t('sod.offBanner', { reason: sod.data.reason ?? '' })}{sod.data.changedAt ? ` · ${new Date(sod.data.changedAt).toLocaleDateString(i18n.language)}` : ''}</span></Callout>
          )}
          <ul className="flex flex-col gap-1.5 text-[12.5px] text-2">
            <li>{t('sod.r1')}</li><li>{t('sod.r2')}</li><li>{t('sod.r3')}</li>
          </ul>
          {!editable && <p className="help">{t('sod.readonly')}</p>}
        </>
      )}
      <Modal open={asking} onOpenChange={setAsking} closeLabel={t('hdr.close')} title={t('sod.off.title')} description={t('sod.off.warn')}
        footer={<><Button variant="ghost" onClick={() => setAsking(false)}>{t('iam.cancel')}</Button><Button variant="danger" disabled={!reason.trim()} loading={busy} onClick={() => void save(false)} data-testid="sod-off-confirm">{t('sod.off.confirm')}</Button></>}>
        <Field label={t('sod.off.reason')} required>{(id) => <Textarea id={id} value={reason} onChange={(e) => setReason(e.target.value)} rows={3} data-testid="sod-reason" />}</Field>
      </Modal>
    </Card>
  );
}
