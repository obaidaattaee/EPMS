import { useEffect, useMemo, useState } from 'react';
import { Link } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { KeyRound, PenLine, RotateCcw, ShieldCheck, ShieldOff, Upload, UserCheck, UserMinus, UserPlus, Users } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, ApiError, useApiList, useApiQuery } from '@epms/api-client';
import { perm } from '@epms/permissions';
import {
  Avatar, Button, Card, CardHeader, Checkbox, Chip, DataTable, Drawer, Field, IconButton, Input, KpiSkeleton, KpiTile, Modal,
  ScreenState, Select, TableSkeleton, Tag, toast, type ColumnDef,
} from '@epms/ui';
import { Page } from '../../../pages/system';
import { useSession } from '../../../lib/session';
import { useQuotaBlocked } from '../../ten/lib';
import { STATUS_TONE, useApiErrorToast, useBilingual, useLastActive } from '../lib';
import { useUserSections } from '../slots';
import type {
  EffectivePermission, InviteUserRequest, PermissionCatalogueDto, RoleDto, UnitDto, UpdateUserRequest, UserDto, UserStatsDto,
} from '../types';

const STATUSES = ['active', 'invited', 'suspended', 'deactivated'] as const;
const SOURCES = ['sso', 'scim', 'hr', 'local'] as const;

export function UsersPage() {
  const { t } = useTranslation();
  const { can } = useSession();
  const L = useBilingual();
  const lastActive = useLastActive();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [filters, setFilters] = useState({ orgUnit: '', status: '', source: '' });
  const [editing, setEditing] = useState<UserDto | 'new' | null>(null);
  const [permsFor, setPermsFor] = useState<UserDto | null>(null);

  // Search runs on the server (the list holds the first 200 rows only), debounced.
  const [search, setSearch] = useState('');
  const [q, setQ] = useState('');
  useEffect(() => { const h = setTimeout(() => setQ(search.trim()), 300); return () => clearTimeout(h); }, [search]);
  const qs = new URLSearchParams(Object.entries({ ...filters, q }).filter(([, v]) => v)).toString();
  const stats = useApiQuery<UserStatsDto>(['iam', 'users', 'stats'], '/iam/users/stats');
  const list = useApiList<UserDto>(['iam', 'users', 'list', qs], `/iam/users${qs ? `?${qs}` : ''}`, 200);
  const units = useApiQuery<UnitDto[]>(['iam', 'org-units'], '/iam/org-units', { staleTime: 300_000 });
  const users = useMemo(() => list.data?.pages.flatMap((p) => p.items) ?? [], [list.data]);
  const total = list.data?.pages[0]?.total ?? users.length;
  const refresh = () => qc.invalidateQueries({ queryKey: ['iam', 'users'] });

  const act = async (fn: () => Promise<unknown>, msg: string) => {
    try { await fn(); toast.success(msg); await refresh(); } catch (e) { onError(e); }
  };

  const columns = useMemo<ColumnDef<UserDto, unknown>[]>(() => [
    {
      id: 'name', accessorFn: (u) => `${u.nameEn} ${u.nameAr ?? ''} ${u.email}`, header: t('users.col.name'), meta: { label: t('users.col.name') },
      cell: ({ row: { original: u } }) => (
        <div className="flex items-center gap-3 min-w-0">
          <Avatar name={L(u.nameEn, u.nameAr)} seed={u.id} size="sm" />
          <div className="min-w-0"><div className="strong truncate">{L(u.nameEn, u.nameAr)}</div><div className="text-[11.5px] muted truncate" dir="ltr">{u.email}</div></div>
        </div>
      ),
    },
    { id: 'dept', accessorFn: (u) => (u.unit ? L(u.unit.en, u.unit.ar) : ''), header: t('users.col.dept'), meta: { label: t('users.col.dept') } },
    {
      id: 'roles', accessorFn: (u) => u.roles.map((r) => r.nameEn).join(' '), header: t('users.col.roles'), meta: { label: t('users.col.roles') }, enableSorting: false,
      cell: ({ row: { original: u } }) => {
        const shown = u.roles.some((r) => !r.baseline) ? u.roles.filter((r) => !r.baseline) : u.roles;
        return (
          <div className="flex flex-wrap gap-1">
            {shown.slice(0, 2).map((r) => <Chip key={r.id} tone={r.baseline ? 'slate' : 'navy'} dot={false}>{L(r.nameEn, r.nameAr)}</Chip>)}
            {shown.length > 2 && <Chip tone="outline" dot={false}>{`+${shown.length - 2}`}</Chip>}
          </div>
        );
      },
    },
    { id: 'source', accessorKey: 'authSource', header: t('users.col.source'), meta: { label: t('users.col.source') }, cell: ({ row: { original: u } }) => <Tag>{t(`iam.source.${u.authSource}`)}</Tag> },
    { id: 'lastActive', accessorFn: (u) => u.lastActiveAt ?? '', header: t('users.col.lastActive'), meta: { label: t('users.col.lastActive') }, cell: ({ row: { original: u } }) => lastActive(u.lastActiveAt) },
    { id: 'status', accessorKey: 'status', header: t('users.col.status'), meta: { label: t('users.col.status') }, cell: ({ row: { original: u } }) => <Chip tone={STATUS_TONE[u.status]}>{t(`iam.status.${u.status}`)}</Chip> },
  ], [t, L, lastActive]);

  const labels = { search: t('users.search'), filters: t('common.filters'), columns: t('common.columns'), previous: t('common.previous'), next: t('common.next'), showing: () => t('users.range', { from: users.length ? 1 : 0, to: users.length, total }), actions: t('common.actions') };
  const anyFilter = Object.values(filters).some(Boolean);
  // TEN-05: at 100 % of the user quota inviting is blocked (the API answers 402); everything else on this page keeps working.
  const usersBlocked = useQuotaBlocked('users');

  return (
    <Page title={t('users.title')} subtitle={t('users.sub')} actions={<>
      {can(perm('roles.manage')) && <Link to="/$page" params={{ page: 'roles' }} className="btn btn-secondary"><KeyRound className="ic" aria-hidden />{t('users.rolesLink')}</Link>}
      {can(perm('users.import')) && <Link to="/$page" params={{ page: 'user-import' }} className="btn btn-secondary"><Upload className="ic" aria-hidden />{t('users.import')}</Link>}
      <Button variant="primary" icon={<UserPlus />} onClick={() => setEditing('new')} disabled={usersBlocked} title={usersBlocked ? t('ten.quota.blockedTip') : undefined} data-testid="invite-user">{t('users.invite')}</Button>
    </>}>
      {stats.isPending ? <div className="grid grid-cols-2 lg:grid-cols-4 gap-4"><KpiSkeleton /><KpiSkeleton /><KpiSkeleton /><KpiSkeleton /></div> : stats.data && (
        <div className="grid grid-cols-2 lg:grid-cols-4 gap-4" data-testid="user-kpis">
          <KpiTile label={t('users.kpi.active')} value={stats.data.active} icon={<UserCheck />} tone="green" />
          <KpiTile label={t('users.kpi.external')} value={stats.data.external} icon={<Users />} tone="violet" />
          <KpiTile label={t('users.kpi.mfa')} value={`${stats.data.mfaCoveragePct}%`} icon={<ShieldCheck />} tone="sky" />
          <KpiTile label={t('users.kpi.leavers')} value={stats.data.leavers30d} icon={<UserMinus />} tone="amber" />
        </div>
      )}
      <Card className="mt-4">
        <CardHeader title={t('users.card')} subtitle={t('users.cardSub')} icon={<Users />} count={total} />
        {list.isPending ? <TableSkeleton rows={8} cols={6} /> : list.error ? <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /> : (
          <DataTable
            data={users}
            columns={columns}
            labels={labels}
            caption={t('users.title')}
            getRowId={(u) => u.id}
            pageSize={15}
            search={{ value: search, onChange: setSearch }}
            empty={t('users.none')}
            filtersPanel={
              <>
                <Field label={t('users.f.dept')}>{(id) => <Select id={id} value={filters.orgUnit} onChange={(e) => setFilters({ ...filters, orgUnit: e.target.value })}
                  options={[{ value: '', label: t('users.f.all') }, ...(units.data ?? []).map((u) => ({ value: u.code, label: L(u.en, u.ar) }))]} />}</Field>
                <Field label={t('users.f.status')}>{(id) => <Select id={id} value={filters.status} onChange={(e) => setFilters({ ...filters, status: e.target.value })}
                  options={[{ value: '', label: t('users.f.all') }, ...STATUSES.map((s) => ({ value: s, label: t(`iam.status.${s}`) }))]} />}</Field>
                <Field label={t('users.f.source')}>{(id) => <Select id={id} value={filters.source} onChange={(e) => setFilters({ ...filters, source: e.target.value })}
                  options={[{ value: '', label: t('users.f.all') }, ...SOURCES.map((s) => ({ value: s, label: t(`iam.source.${s}`) }))]} />}</Field>
                {anyFilter && <Button size="sm" variant="ghost" className="self-end" onClick={() => setFilters({ orgUnit: '', status: '', source: '' })}>{t('users.f.clear')}</Button>}
              </>
            }
            rowActions={(u) => (
              <>
                <IconButton label={t('users.act.perms')} onClick={() => setPermsFor(u)}><KeyRound /></IconButton>
                <IconButton label={t('users.act.edit')} onClick={() => setEditing(u)}><PenLine /></IconButton>
                {u.mfaEnrolled && !u.managedByIdp && <IconButton label={t('users.act.resetMfa')} onClick={() => void act(() => api.post(`/iam/users/${u.id}/reset-mfa`), t('users.mfaReset'))}><RotateCcw /></IconButton>}
                {u.status === 'suspended'
                  ? <IconButton label={t('users.act.reactivate')} onClick={() => void act(() => api.post(`/iam/users/${u.id}/reactivate`), t('users.reactivated'))}><UserCheck /></IconButton>
                  : u.status !== 'deactivated' && <IconButton tone="danger" label={t('users.act.suspend')} onClick={() => void act(() => api.post(`/iam/users/${u.id}/suspend`), t('users.suspended'))}><ShieldOff /></IconButton>}
              </>
            )}
            footer={list.hasNextPage ? <Button size="sm" loading={list.isFetchingNextPage} onClick={() => void list.fetchNextPage()}>{t('users.more')}</Button> : undefined}
          />
        )}
        {!list.isPending && !list.error && users.length === 0 && <ScreenState kind="empty" title={t('users.empty.t')} description={t('users.empty.d')} />}
      </Card>
      {editing && <UserModal user={editing === 'new' ? null : editing} units={units.data ?? []} onClose={() => setEditing(null)} onSaved={() => void refresh()} />}
      <PermissionsDrawer user={permsFor} onClose={() => setPermsFor(null)} />
    </Page>
  );
}

function UserModal({ user, units, onClose, onSaved }: { user: UserDto | null; units: UnitDto[]; onClose: () => void; onSaved: () => void }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const onError = useApiErrorToast();
  const roles = useApiQuery<RoleDto[]>(['iam', 'roles'], '/iam/roles');
  const [form, setForm] = useState({
    nameEn: user?.nameEn ?? '', nameAr: user?.nameAr ?? '', email: user?.email ?? '', orgUnitCode: user?.unit?.code ?? '',
    roles: user?.roles.map((r) => r.id) ?? [], external: false,
  });
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const locked = user?.managedByIdp ?? false;

  const save = async () => {
    const e: Record<string, string> = {};
    if (!form.nameEn.trim()) e.nameEn = t('form.required');
    if (!/^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(form.email.trim())) e.email = t('form.email');
    if (!locked && !form.orgUnitCode) e.orgUnitCode = t('form.required');
    setErrors(e);
    if (Object.keys(e).length) return;
    setBusy(true);
    try {
      if (user) {
        const body: UpdateUserRequest = locked ? { roles: form.roles } : { nameEn: form.nameEn.trim(), nameAr: form.nameAr.trim() || null, email: form.email.trim(), orgUnitCode: form.orgUnitCode || null, roles: form.roles };
        await api.patch(`/iam/users/${user.id}`, body);
        toast.success(t('users.updated'));
      } else {
        const body: InviteUserRequest = { nameEn: form.nameEn.trim(), nameAr: form.nameAr.trim() || null, email: form.email.trim(), orgUnitCode: form.orgUnitCode || null, roles: form.roles, external: form.external };
        await api.post('/iam/users/invitations', body);
        toast.success(t('users.invited'));
      }
      onSaved();
      onClose();
    } catch (err) {
      const fields = err instanceof ApiError ? Object.entries(err.fieldErrors) : [];
      if (fields.length) setErrors(Object.fromEntries(fields.map(([k, v]) => [k.charAt(0).toLowerCase() + k.slice(1), v[0] ?? ''])));
      else onError(err);
    } finally { setBusy(false); }
  };

  return (
    <Modal open onOpenChange={(o) => !o && onClose()} size="lg" closeLabel={t('hdr.close')}
      title={user ? t('users.modal.edit') : t('users.modal.invite')} description={locked ? t('iam.managedByIdp') : undefined}
      footer={<><Button variant="ghost" onClick={onClose}>{t('iam.cancel')}</Button><Button variant="primary" loading={busy} onClick={() => void save()} data-testid="user-save">{user ? t('iam.save') : t('users.modal.send')}</Button></>}>
      <div className="grid sm:grid-cols-2 gap-4">
        <Field label={t('users.modal.nameEn')} required error={errors.nameEn}>{(id, d) => <Input id={id} aria-describedby={d} dir="ltr" disabled={locked} value={form.nameEn} invalid={!!errors.nameEn} onChange={(e) => setForm({ ...form, nameEn: e.target.value })} data-testid="user-name-en" />}</Field>
        <Field label={t('users.modal.nameAr')}>{(id) => <Input id={id} dir="rtl" disabled={locked} value={form.nameAr} onChange={(e) => setForm({ ...form, nameAr: e.target.value })} />}</Field>
        <Field label={t('users.modal.email')} required error={errors.email}>{(id, d) => <Input id={id} aria-describedby={d} type="email" dir="ltr" disabled={locked} value={form.email} invalid={!!errors.email} onChange={(e) => setForm({ ...form, email: e.target.value })} data-testid="user-email" />}</Field>
        <Field label={t('users.modal.dept')} required error={errors.orgUnitCode}>{(id, d) => <Select id={id} aria-describedby={d} invalid={!!errors.orgUnitCode} disabled={locked} value={form.orgUnitCode} onChange={(e) => setForm({ ...form, orgUnitCode: e.target.value })}
          options={[{ value: '', label: t('users.modal.selectDept') }, ...units.map((u) => ({ value: u.code, label: L(u.en, u.ar) }))]} />}</Field>
      </div>
      <fieldset className="mt-4">
        <legend className="label mb-2">{t('users.modal.roles')}</legend>
        <div className="flex flex-wrap gap-2">
          {(roles.data ?? []).map((r) => (
            <label key={r.id} className="tag !h-8 !px-3 cursor-pointer inline-flex items-center gap-2">
              <input type="checkbox" className="check" checked={form.roles.includes(r.id)}
                onChange={(e) => setForm({ ...form, roles: e.target.checked ? [...form.roles, r.id] : form.roles.filter((x) => x !== r.id) })} />
              <span>{L(r.nameEn, r.nameAr)}</span>
            </label>
          ))}
        </div>
      </fieldset>
      {!user && <div className="mt-4"><Checkbox label={t('users.modal.external')} checked={form.external} onChange={(e) => setForm({ ...form, external: e.target.checked })} /></div>}
    </Modal>
  );
}

function PermissionsDrawer({ user, onClose }: { user: UserDto | null; onClose: () => void }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const eff = useApiQuery<EffectivePermission[]>(['iam', 'users', 'eff', user?.id], `/iam/users/${user?.id}/effective-permissions`, { enabled: !!user });
  const cat = useApiQuery<PermissionCatalogueDto>(['iam', 'permissions'], '/iam/permissions', { enabled: !!user, staleTime: 600_000 });
  const label = useMemo(() => new Map((cat.data?.permissions ?? []).map((p) => [p.key, L(p.labelEn, p.labelAr)])), [cat.data, L]);
  const scopeLabel = (s: string) => { const l = cat.data?.scopeLabels[s]; return l ? L(l[0], l[1]) : s; };
  const sections = useUserSections();

  return (
    <Drawer open={!!user} onOpenChange={(o) => !o && onClose()} closeLabel={t('hdr.close')} title={user ? L(user.nameEn, user.nameAr) : ''}
      footer={<Button variant="primary" onClick={onClose}>{t('hdr.close')}</Button>}>
      {user && (
        <div className="flex flex-col gap-5">
          <div>
            <div className="label mb-2">{t('users.col.roles')}</div>
            <div className="flex flex-wrap gap-2">{user.roles.map((r) => <Chip key={r.id} tone="navy" dot={false}>{L(r.nameEn, r.nameAr)}</Chip>)}</div>
            <p className="help mt-2">{t('users.perms.sub')}</p>
          </div>
          {eff.isPending ? <TableSkeleton rows={6} cols={3} /> : eff.error ? <ScreenState kind="error" traceId={eff.error.traceId} onRetry={() => void eff.refetch()} /> : eff.data!.length === 0 ? (
            <ScreenState kind="empty" title={t('users.perms.none')} />
          ) : (
            <div className="border border-[var(--border)] rounded-lg overflow-hidden" data-testid="effective-permissions">
              <table className="tbl">
                <caption className="sr-only">{t('users.perms.title')}</caption>
                <thead><tr><th>{t('roles.permission')}</th><th>{t('users.perms.scope')}</th><th>{t('users.perms.from')}</th></tr></thead>
                <tbody>
                  {eff.data!.map((p) => (
                    <tr key={p.key}>
                      <td className="strong !whitespace-normal">{label.get(p.key) ?? p.key}</td>
                      <td><div className="flex flex-wrap gap-1">{p.scopes.map((s) => <Tag key={s}>{scopeLabel(s)}</Tag>)}</div></td>
                      <td className="!whitespace-normal text-[12px] text-2">{p.sources.map((s) => L(s.nameEn, s.nameAr)).join(' · ')}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
          {sections.map((S) => <S.component key={S.id} userId={user.id} />)}
        </div>
      )}
    </Drawer>
  );
}
