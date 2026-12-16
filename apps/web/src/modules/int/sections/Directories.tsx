import { useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { FlaskConical, History, Plug, Plus, RefreshCw, Trash2 } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { ApiError, api, useApiQuery } from '@epms/api-client';
import {
  Button, Callout, Card, CardHeader, CardSkeleton, Chip, Drawer, Field, IconButton, Input, RadioCards, ScreenState, Select, Stepper, Switch, TableSkeleton, cn, toast,
} from '@epms/ui';
import { ConfirmModal } from '../../adm/components';
import { fieldErrorsOf } from '../../adm/lib';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import type { RoleDto } from '../../iam/types';
import { DEFAULT_MAPPING, DEFAULT_PORT, DIRECTORY_FIELDS, DIRECTORY_KINDS, INT_KEY, MAPPING_FIELDS, RUN_TONE, filledSecrets, scheduleLabel } from '../lib';
import { ConfigFields, ConnectorChip, DIRECTORY_ICON, TestResultLine, useIntErrText, useIntFmt } from '../components';
import type { DirRunDto, DirectoryDto, DirectoryKind, DirectoryListDto, DirectoryRules, DirectorySchedule, DirectoryTestDto } from '../types';

export const DIRS_KEY = [...INT_KEY, 'directories'];
export const useDirectories = (enabled = true) => useApiQuery<DirectoryListDto>(DIRS_KEY, '/int/directories', { enabled });

/** Directory connectors (M20 §7.2b): one card per kind, a five-step wizard, and the sync history. */
export function Directories() {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const fmt = useIntFmt();
  const list = useDirectories();
  const [editing, setEditing] = useState<{ kind: DirectoryKind; dir: DirectoryDto | null } | null>(null);
  const [syncing, setSyncing] = useState<string | null>(null);
  const [historyOf, setHistoryOf] = useState<string | null>(null);

  if (list.isPending) return <div className="grid sm:grid-cols-2 gap-3">{DIRECTORY_KINDS.map((k) => <CardSkeleton key={k} />)}</div>;
  if (list.error) return <Card><ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /></Card>;
  const { items, kinds } = list.data;
  const available = (k: DirectoryKind) => kinds.find((x) => x.kind === k)?.availableInDeployment ?? true;
  const history = items.find((d) => d.id === historyOf) ?? items[0] ?? null;

  const sync = async (d: DirectoryDto) => {
    setSyncing(d.id);
    try { await api.post<DirRunDto>(`/int/directories/${d.id}/sync`); toast.success(t('int.dir.syncStarted')); await qc.invalidateQueries({ queryKey: DIRS_KEY }); }
    catch (e) { onError(e); } finally { setSyncing(null); }
  };

  return (
    <div className="flex flex-col gap-4" data-testid="int-dirs">
      <div className="grid sm:grid-cols-2 gap-3">
        {DIRECTORY_KINDS.map((k) => {
          const d = items.find((x) => x.kind === k) ?? null;
          const ok = available(k);
          const { icon: Icon, tone } = DIRECTORY_ICON[k];
          const name = t(`int.dir.k.${k}`);
          return (
            <div key={k} className="card p-4 flex flex-col gap-3" data-testid="int-dir" data-kind={k}>
              <div className="flex items-center gap-3">
                <span className={cn('tile', tone)} aria-hidden><Icon className="ic" /></span>
                <div className="flex-1 min-w-0"><h3 className="font-bold text-[14px]">{name}</h3><div className="text-[11.5px] muted">{t(`int.dir.k.${k}D`)}</div></div>
                <ConnectorChip status={d?.status ?? 'not_connected'} unavailable={!ok} />
              </div>
              {d && (
                <div className="text-[12px] muted" data-testid="int-dir-last">
                  {d.lastSyncAt ? t('int.dir.lastSync', { when: fmt.dateTime(d.lastSyncAt) }) : t('int.dir.neverSynced')}
                  {d.lastRun && <> · {t('int.dir.counts', { created: fmt.num(d.lastRun.created), updated: fmt.num(d.lastRun.updated), deactivated: fmt.num(d.lastRun.deactivated) })}</>}
                  <> · {(() => { const l = scheduleLabel(d.schedule); return t(l.key, l.params); })()}</>
                </div>
              )}
              {!ok && <p className="text-[12px] muted">{t('int.unavailableD')}</p>}
              <div className="flex gap-2 flex-wrap mt-auto">
                <Button size="sm" variant={d ? 'ghost' : 'secondary'} disabled={!ok} onClick={() => setEditing({ kind: k, dir: d })} aria-label={`${d ? t('int.configure') : t('int.connect')} · ${name}`} data-testid="int-dir-configure">
                  {d ? t('int.configure') : t('int.connect')}
                </Button>
                {d && <Button size="sm" variant="secondary" icon={<RefreshCw />} disabled={!ok || d.status === 'disabled'} loading={syncing === d.id} onClick={() => void sync(d)} data-testid="int-dir-sync">{t('int.dir.syncNow')}</Button>}
              </div>
            </div>
          );
        })}
      </div>
      {history && <SyncHistory dir={history} all={items} onPick={setHistoryOf} />}
      {editing && <DirectoryWizard kind={editing.kind} dir={editing.dir} onClose={() => setEditing(null)} />}
    </div>
  );
}

function SyncHistory({ dir, all, onPick }: { dir: DirectoryDto; all: readonly DirectoryDto[]; onPick: (id: string) => void }) {
  const { t } = useTranslation();
  const fmt = useIntFmt();
  const runs = useApiQuery<{ items: DirRunDto[] }>([...DIRS_KEY, dir.id, 'runs'], `/int/directories/${dir.id}/runs`);
  return (
    <Card data-testid="int-dir-history">
      <CardHeader icon={<History />} tone="t-slate" title={t('int.dir.history')} subtitle={t('int.dir.historyD')}
        actions={all.length > 1 && <Select aria-label={t('int.dir.pick')} value={dir.id} onChange={(e) => onPick(e.target.value)} options={all.map((d) => ({ value: d.id, label: d.name || t(`int.dir.k.${d.kind}`) }))} />} />
      {runs.isPending ? <TableSkeleton rows={3} cols={6} /> : runs.error ? <ScreenState kind="error" traceId={runs.error.traceId} onRetry={() => void runs.refetch()} /> : runs.data.items.length === 0 ? (
        <ScreenState kind="empty" title={t('int.dir.noRuns')} />
      ) : (
        <div className="tbl-wrap">
          <table className="tbl">
            <caption className="sr-only">{t('int.dir.history')}</caption>
            <thead><tr>
              <th scope="col">{t('int.dir.started')}</th><th scope="col" className="hidden sm:table-cell">{t('int.dir.trigger')}</th>
              <th scope="col" className="text-end">{t('int.dir.created')}</th><th scope="col" className="text-end">{t('int.dir.updated')}</th>
              <th scope="col" className="text-end hidden md:table-cell">{t('int.dir.deactivated')}</th><th scope="col" className="text-end hidden md:table-cell">{t('int.dir.errors')}</th><th scope="col">{t('int.status')}</th>
            </tr></thead>
            <tbody>
              {runs.data.items.map((r) => (
                <tr key={r.id} data-testid="int-dir-run">
                  <td className="num whitespace-nowrap">{fmt.dateTime(r.startedAt)}{r.dryRun && <Chip tone="violet" dot={false} className="ms-2">{t('int.dir.dryRunChip')}</Chip>}</td>
                  <td className="hidden sm:table-cell">{t(`int.trigger.${r.trigger}`, { defaultValue: r.trigger })}</td>
                  <td className="num text-end">{fmt.num(r.created)}</td><td className="num text-end">{fmt.num(r.updated)}</td>
                  <td className="num text-end hidden md:table-cell">{fmt.num(r.deactivated)}</td><td className={cn('num text-end hidden md:table-cell', r.errors > 0 && 'c-danger')}>{fmt.num(r.errors)}</td>
                  <td><Chip tone={RUN_TONE[r.status]}>{t(`int.run.${r.status}`)}</Chip></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </Card>
  );
}

interface Form {
  name: string; config: Record<string, unknown>; secrets: Record<string, string>; federation: boolean; mapping: Record<string, string>; rules: DirectoryRules; schedule: DirectorySchedule;
}
const emptyRules: DirectoryRules = { groupRoles: [], groupGroups: [], defaultRoleKey: null, deactivateOnRemoval: true, scopeFilter: null };

function DirectoryWizard({ kind, dir, onClose }: { kind: DirectoryKind; dir: DirectoryDto | null; onClose: () => void }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const errText = useIntErrText();
  const L = useBilingual();
  const fmt = useIntFmt();
  const roles = useApiQuery<RoleDto[]>(['iam', 'roles'], '/iam/roles', { retry: false });
  const [id, setId] = useState<string | null>(dir?.id ?? null);
  const [secretsSet, setSecretsSet] = useState<string[]>(dir?.secretsSet ?? []);
  const [step, setStep] = useState(0);
  const [form, setForm] = useState<Form>(() => ({
    name: dir?.name ?? t(`int.dir.k.${kind}`),
    config: { ...(DEFAULT_PORT[kind] ? { port: DEFAULT_PORT[kind], ldaps: true } : {}), ...dir?.config },
    secrets: {}, federation: dir?.federation ?? false,
    mapping: { ...DEFAULT_MAPPING[kind], ...dir?.mapping }, rules: dir?.rules ?? emptyRules, schedule: dir?.schedule ?? { mode: 'daily', at: '02:00' },
  }));
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState<'test' | 'dry' | 'save' | 'delete' | null>(null);
  const [test, setTest] = useState<DirectoryTestDto | null>(null);
  const [dry, setDry] = useState<DirRunDto | null>(null);
  const [confirmRemove, setConfirmRemove] = useState(false);
  const steps = [t('int.dir.w.connection'), t('int.dir.w.mapping'), t('int.dir.w.rules'), t('int.dir.w.schedule'), t('int.dir.w.dry')];
  const set = (patch: Partial<Form>) => setForm((f) => ({ ...f, ...patch }));
  const setRules = (patch: Partial<DirectoryRules>) => setForm((f) => ({ ...f, rules: { ...f.rules, ...patch } }));

  /** Saves (create or update) and returns the id; field errors send the admin back to the step that owns them. */
  const persist = async (): Promise<string | null> => {
    setErrors({});
    const secrets = filledSecrets(form.secrets);
    const body = {
      kind, name: form.name.trim(), config: form.config, federation: kind === 'ldap' && form.federation, mapping: form.mapping,
      rules: { ...form.rules, groupRoles: form.rules.groupRoles.filter((r) => r.group.trim() && r.roleKey), groupGroups: form.rules.groupGroups.filter((r) => r.group.trim() && r.groupName.trim()), scopeFilter: form.rules.scopeFilter?.trim() || null },
      schedule: form.schedule.mode === 'daily' ? form.schedule : { mode: form.schedule.mode, at: null }, ...(Object.keys(secrets).length ? { secrets } : {}),
    };
    try {
      const res = id ? (await api.put<DirectoryDto>(`/int/directories/${id}`, body)).data : await api.post<DirectoryDto>('/int/directories', body);
      setId(res.id); setSecretsSet(res.secretsSet); set({ secrets: {} });
      void qc.invalidateQueries({ queryKey: DIRS_KEY });
      return res.id;
    } catch (e) {
      if (e instanceof ApiError && e.code === 'role_not_grantable') { setErrors({ rules: 'role_not_grantable' }); setStep(2); return null; }
      const fe = fieldErrorsOf(e);
      if (fe) {
        const clean = Object.fromEntries(Object.entries(fe).map(([k, v]) => [k.replace(/^(config|secrets)\./, ''), v]));
        setErrors(clean);
        const keys = Object.keys(fe).join(' ');
        setStep(/rules/.test(keys) ? 2 : /mapping/.test(keys) ? 1 : /schedule/.test(keys) ? 3 : 0);
      } else onError(e);
      return null;
    }
  };
  const runTest = async () => {
    setBusy('test'); setTest(null);
    try { const at = await persist(); if (at) setTest(await api.post<DirectoryTestDto>(`/int/directories/${at}/test`)); } catch (e) { onError(e); } finally { setBusy(null); }
  };
  const runDry = async () => {
    setBusy('dry'); setDry(null);
    try { const at = await persist(); if (at) setDry(await api.post<DirRunDto>(`/int/directories/${at}/dry-run`)); } catch (e) { onError(e); } finally { setBusy(null); }
  };
  const save = async () => {
    setBusy('save');
    try { if (await persist()) { toast.success(t('int.saved')); onClose(); } } finally { setBusy(null); }
  };
  const remove = async () => {
    if (!id) return;
    setBusy('delete');
    try { await api.delete(`/int/directories/${id}`); toast.success(t('int.dir.removed')); await qc.invalidateQueries({ queryKey: DIRS_KEY }); onClose(); }
    catch (e) { onError(e); } finally { setBusy(null); }
  };

  const roleOptions = roles.data ? [{ value: '', label: '—' }, ...roles.data.map((r) => ({ value: r.key, label: L(r.nameEn, r.nameAr) }))] : null;

  return (
    <Drawer open onOpenChange={(o) => !o && onClose()} title={`${dir ? t('int.configure') : t('int.connect')} · ${t(`int.dir.k.${kind}`)}`} closeLabel={t('hdr.close')}
      footer={<>
        {id && step === 0 && <IconButton label={t('int.dir.remove')} tone="danger" className="me-auto" disabled={!!busy} onClick={() => setConfirmRemove(true)} data-testid="int-dir-remove"><Trash2 /></IconButton>}
        {step > 0 && <Button variant="ghost" onClick={() => setStep(step - 1)}>{t('uimp.prev')}</Button>}
        {step < 4 && <Button variant="primary" disabled={!form.name.trim()} onClick={() => setStep(step + 1)} data-testid="int-dir-next">{t('uimp.next')}</Button>}
        {step === 4 && <Button variant="primary" loading={busy === 'save'} disabled={!!busy} onClick={() => void save()} data-testid="int-dir-save">{t('common.save')}</Button>}
      </>}>
      <div className="flex flex-col gap-4" data-testid="int-dir-wizard" data-kind={kind}>
        <div className="overflow-x-auto pb-1"><Stepper steps={steps} current={step} label={t('int.dir.wizard')} /></div>

        {step === 0 && <>
          <Field label={t('int.name')} required>{(fid) => <Input id={fid} value={form.name} onChange={(e) => set({ name: e.target.value })} data-testid="int-dir-name" />}</Field>
          <ConfigFields fields={DIRECTORY_FIELDS[kind]} values={form.config} onChange={(k, v) => set({ config: { ...form.config, [k]: v } })}
            secrets={form.secrets} onSecret={(k, v) => set({ secrets: { ...form.secrets, [k]: v } })} secretsSet={secretsSet} errors={errors} testIdPrefix="int-dir-f" />
          {kind === 'entra' && <Callout className="callout-info">{t('int.dir.graphPerms')}</Callout>}
          {kind === 'ldap' && <Switch label={t('int.dir.federation')} checked={form.federation} onChange={(e) => set({ federation: e.target.checked })} data-testid="int-dir-federation" />}
          <div><Button variant="secondary" icon={<Plug />} loading={busy === 'test'} disabled={!!busy} onClick={() => void runTest()} data-testid="int-dir-test">{t('int.test')}</Button></div>
          <TestResultLine result={test} />
          {test?.ok && test.sampleUsers != null && <p className="text-[12.5px] muted" data-testid="int-dir-sample">{t('int.dir.sample', { count: test.sampleUsers, n: fmt.num(test.sampleUsers) })}</p>}
        </>}

        {step === 1 && <>
          <p className="help">{t('int.dir.mappingHelp')}</p>
          <div className="flex flex-col gap-2">
            {MAPPING_FIELDS.map((f) => (
              <div key={f} className="grid grid-cols-[minmax(0,1fr)_minmax(0,1fr)] gap-2 items-center">
                <label htmlFor={`map-${f}`} className="text-[13px] font-medium">{t(`int.map.${f}`)}</label>
                <Input id={`map-${f}`} dir="ltr" className="mono text-[12px]" value={form.mapping[f] ?? ''} onChange={(e) => set({ mapping: { ...form.mapping, [f]: e.target.value } })} data-testid={`int-map-${f}`} />
              </div>
            ))}
          </div>
        </>}

        {step === 2 && <>
          {errors.rules && <Callout className="callout-warning"><span role="alert" data-testid="int-dir-rules-error">{errText(errors.rules)}</span></Callout>}
          <fieldset className="flex flex-col gap-2">
            <legend className="label">{t('int.dir.groupRoles')}</legend>
            {form.rules.groupRoles.map((r, i) => (
              <div key={i} className="grid grid-cols-[minmax(0,1fr)_minmax(0,1fr)_auto] gap-2 items-center" data-testid="int-dir-grouprole">
                <Input aria-label={t('int.dir.group')} dir="ltr" className="mono text-[12px]" placeholder="cn=finance-managers" value={r.group}
                  onChange={(e) => setRules({ groupRoles: form.rules.groupRoles.map((x, j) => (j === i ? { ...x, group: e.target.value } : x)) })} />
                <RolePick options={roleOptions} label={t('int.dir.role')} value={r.roleKey} onChange={(v) => setRules({ groupRoles: form.rules.groupRoles.map((x, j) => (j === i ? { ...x, roleKey: v } : x)) })} />
                <IconButton label={t('int.dir.removeRule')} tone="danger" onClick={() => setRules({ groupRoles: form.rules.groupRoles.filter((_, j) => j !== i) })}><Trash2 /></IconButton>
              </div>
            ))}
            <div><Button size="sm" icon={<Plus />} onClick={() => setRules({ groupRoles: [...form.rules.groupRoles, { group: '', roleKey: '' }] })} data-testid="int-dir-add-role">{t('int.dir.addRule')}</Button></div>
          </fieldset>
          <fieldset className="flex flex-col gap-2">
            <legend className="label">{t('int.dir.groupGroups')}</legend>
            {form.rules.groupGroups.map((r, i) => (
              <div key={i} className="grid grid-cols-[minmax(0,1fr)_minmax(0,1fr)_auto] gap-2 items-center">
                <Input aria-label={t('int.dir.group')} dir="ltr" className="mono text-[12px]" value={r.group} onChange={(e) => setRules({ groupGroups: form.rules.groupGroups.map((x, j) => (j === i ? { ...x, group: e.target.value } : x)) })} />
                <Input aria-label={t('int.dir.epmsGroup')} value={r.groupName} onChange={(e) => setRules({ groupGroups: form.rules.groupGroups.map((x, j) => (j === i ? { ...x, groupName: e.target.value } : x)) })} />
                <IconButton label={t('int.dir.removeRule')} tone="danger" onClick={() => setRules({ groupGroups: form.rules.groupGroups.filter((_, j) => j !== i) })}><Trash2 /></IconButton>
              </div>
            ))}
            <div><Button size="sm" icon={<Plus />} onClick={() => setRules({ groupGroups: [...form.rules.groupGroups, { group: '', groupName: '' }] })}>{t('int.dir.addRule')}</Button></div>
          </fieldset>
          <Field label={t('int.dir.defaultRole')}>{(fid) => <RolePick id={fid} options={roleOptions} label={t('int.dir.defaultRole')} value={form.rules.defaultRoleKey ?? ''} onChange={(v) => setRules({ defaultRoleKey: v || null })} />}</Field>
          <Switch label={t('int.dir.deactivate')} checked={form.rules.deactivateOnRemoval} onChange={(e) => setRules({ deactivateOnRemoval: e.target.checked })} data-testid="int-dir-deactivate" />
          <Field label={t('int.dir.scope')} help={t('int.dir.scopeHelp')}>{(fid, d) => <Input id={fid} aria-describedby={d} dir="ltr" className="mono text-[12px]" value={form.rules.scopeFilter ?? ''} onChange={(e) => setRules({ scopeFilter: e.target.value })} data-testid="int-dir-scope" />}</Field>
        </>}

        {step === 3 && <>
          <RadioCards name="dir-schedule" label={t('int.dir.w.schedule')} columns={1} value={form.schedule.mode}
            onChange={(v) => set({ schedule: { mode: v as DirectorySchedule['mode'], at: v === 'daily' ? form.schedule.at ?? '02:00' : null } })}
            options={(['manual', 'hourly', 'daily'] as const).map((m) => ({ value: m, title: t(`int.sched.mode.${m}`), description: t(`int.sched.mode.${m}D`) }))} />
          {form.schedule.mode === 'daily' && (
            <Field label={t('int.sched.at')} help={t('int.sched.tenantTime')}>{(fid, d) => <Input id={fid} aria-describedby={d} type="time" dir="ltr" value={form.schedule.at ?? '02:00'} onChange={(e) => set({ schedule: { mode: 'daily', at: e.target.value } })} data-testid="int-dir-at" />}</Field>
          )}
        </>}

        {step === 4 && <>
          <p className="help">{t('int.dir.dryHelp')}</p>
          <div><Button variant="secondary" icon={<FlaskConical />} loading={busy === 'dry'} disabled={!!busy} onClick={() => void runDry()} data-testid="int-dir-dry">{t('int.dir.runDry')}</Button></div>
          {dry && (
            <div className="grid grid-cols-2 gap-2" data-testid="int-dir-dry-result">
              {(['created', 'updated', 'deactivated', 'errors'] as const).map((k) => (
                <div key={k} className="p-3 rounded-xl bg-[var(--surface-2)]"><div className="text-[12px] muted">{t(`int.dir.${k}`)}</div><div className={cn('font-bold text-[20px] num', k === 'errors' && dry[k] > 0 && 'c-danger')}>{fmt.num(dry[k])}</div></div>
              ))}
              <p className="col-span-2 text-[12px] muted">{t('int.dir.dryNote')}</p>
            </div>
          )}
        </>}
      </div>
      <ConfirmModal open={confirmRemove} danger busy={busy === 'delete'} title={t('int.dir.removeQ', { name: form.name })} body={t('int.dir.removeD')} confirmLabel={t('int.dir.remove')}
        onConfirm={() => void remove()} onClose={() => setConfirmRemove(false)} />
    </Drawer>
  );
}

/** Role picker by role key; a free-text key when the role list can't be read. */
function RolePick({ id, options, value, onChange, label }: { id?: string; options: { value: string; label: string }[] | null; value: string; onChange: (v: string) => void; label: string }) {
  return options
    ? <Select id={id} aria-label={id ? undefined : label} value={value} onChange={(e) => onChange(e.target.value)} options={options} data-testid="int-dir-role" />
    : <Input id={id} aria-label={id ? undefined : label} dir="ltr" value={value} onChange={(e) => onChange(e.target.value)} data-testid="int-dir-role" />;
}
