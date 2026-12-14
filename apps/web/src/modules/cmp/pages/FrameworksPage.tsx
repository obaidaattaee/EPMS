import { useState } from 'react';
import { Link, useNavigate } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { ArrowRight, FileUp, Info, Landmark, Plus } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Button, Callout, CardSkeleton, Field, Input, Modal, Ring, ScreenState, Select, toast } from '@epms/ui';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import { useNum } from '../../pub/lib';
import { CMP_KEY, FwBar, pctOf } from '../lib';
import type { FrameworkInfo, FrameworkList } from '../types';

/**
 * Frameworks (M15 §7.1, CMP-01): one card per current framework version with % ready, controls, gaps, domains and per-domain bars.
 * Managers can add a framework, import one and switch a framework on or off (mappings are kept).
 */
export function FrameworksPage() {
  const { t } = useTranslation();
  const list = useApiQuery<FrameworkList>([...CMP_KEY, 'frameworks'], '/frameworks');
  const [adding, setAdding] = useState(false);
  const canManage = list.data?.canManage ?? false;

  return (
    <div className="page" data-testid="cmp-frameworks">
      <div className="page-h">
        <div><h2 className="page-title">{t('nav.frameworks')}</h2><p className="page-sub">{t('cmp.fw.sub')}</p></div>
        {canManage && (
          <div className="flex gap-2">
            <Link to="/frameworks/import" className="btn btn-secondary" data-testid="cmp-import"><FileUp className="ic" aria-hidden />{t('cmp.fw.import')}</Link>
            <Button variant="primary" icon={<Plus />} onClick={() => setAdding(true)} data-testid="cmp-add">{t('cmp.fw.add')}</Button>
          </div>
        )}
      </div>
      <Callout icon={<Info className="ic c-info" />} className="text-[13px] mb-4">{t('cmp.fw.note')}</Callout>
      {list.isPending ? <div className="grid md:grid-cols-2 2xl:grid-cols-4 gap-4">{Array.from({ length: 4 }, (_, i) => <CardSkeleton key={i} />)}</div>
        : list.error ? <ScreenState kind={list.error.status === 403 ? 'forbidden' : 'error'} traceId={list.error.traceId} onRetry={() => void list.refetch()} />
        : list.data.items.length === 0 ? <ScreenState kind="empty" title={t('cmp.fw.empty')} description={t('cmp.fw.emptyD')} action={canManage ? (
          <div className="flex flex-wrap justify-center gap-2">
            <Link to="/frameworks/import" className="btn btn-secondary"><FileUp className="ic" aria-hidden />{t('cmp.fw.import')}</Link>
            <Button variant="primary" icon={<Plus />} onClick={() => setAdding(true)}>{t('cmp.fw.add')}</Button>
          </div>) : undefined} />
        : <div className="grid md:grid-cols-2 2xl:grid-cols-4 gap-4">{list.data.items.map((f) => <FrameworkCard key={f.id} f={f} canManage={canManage} />)}</div>}
      <AddFrameworkModal open={adding} onOpenChange={setAdding} />
    </div>
  );
}

function FrameworkCard({ f, canManage }: { f: FrameworkInfo; canManage: boolean }) {
  const { t } = useTranslation();
  const bi = useBilingual();
  const num = useNum();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [busy, setBusy] = useState(false);
  const [confirm, setConfirm] = useState(false);
  const name = bi(f.nameEn, f.nameAr);
  const toggle = async () => {
    setConfirm(false);
    setBusy(true);
    try {
      await api.post(`/frameworks/${f.id}/${f.active ? 'deactivate' : 'activate'}`);
      toast.success(t(f.active ? 'cmp.fw.deactivated' : 'cmp.fw.activated', { name }));
      await qc.invalidateQueries({ queryKey: CMP_KEY });
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  return (
    <article className={`card lift overflow-hidden ${f.active ? '' : '[&_svg]:grayscale [&_.bar]:grayscale [&_.bar]:opacity-70'}`} data-testid="cmp-fw-card" data-short={f.short} data-active={f.active}>
      {/* Inactive: only the colour and the charts fade, so its text keeps full contrast (WCAG AA). */}
      <div className={`h-1.5 ${f.active ? '' : 'opacity-40'}`} style={{ background: f.color }} />
      <div className="p-5">
        <div className="flex items-start gap-3">
          <div className="min-w-0 flex-1">
            <h3 className="font-bold text-[15px] leading-tight">{name}</h3>
            <div className="text-[12px] muted mt-1">{bi(f.authorityEn, f.authorityAr)} · <span className="num">{t('cmp.vLabel', { v: f.version })}</span>{!f.active && <> · {t('cmp.fw.inactive')}</>}</div>
          </div>
          <label className="flex items-center gap-2" title={t('cmp.fw.active')}>
            <input type="checkbox" className="switch" checked={f.active} disabled={!canManage || busy} onChange={() => (f.active ? setConfirm(true) : void toggle())}
              aria-label={t('cmp.fw.activeOf', { name })} data-testid="cmp-fw-active" />
          </label>
        </div>
        <div className="flex items-center gap-5 mt-4">
          <Ring value={f.pct} size={92} stroke={9} color={f.color} label={t('cmp.fw.readyOf', { name, pct: f.pct })}>
            <span className="text-[20px] font-bold num">{f.pct}%</span>
          </Ring>
          <div className="flex-1 grid grid-cols-2 gap-2 text-center">
            <div className="p-2 rounded-xl bg-[var(--surface-2)]"><div className="font-bold text-[18px] num" data-testid="cmp-fw-controls">{num(f.controls)}</div><div className="text-[11px] muted">{t('cmp.controls')}</div></div>
            <div className="p-2 rounded-xl bg-[var(--surface-2)]"><div className="font-bold text-[18px] num c-danger" data-testid="cmp-fw-gaps">{num(f.controls - f.mapped)}</div><div className="text-[11px] muted">{t('cmp.gaps')}</div></div>
            <div className="p-2 rounded-xl bg-[var(--surface-2)] col-span-2"><div className="font-bold text-[18px] num">{num(f.domains.length)}</div><div className="text-[11px] muted">{t('cmp.domains')}</div></div>
          </div>
        </div>
        <ul className="flex flex-col gap-1.5 mt-4">
          {f.domains.map((d) => {
            const dn = bi(d.nameEn, d.nameAr);
            return (
              <li key={d.id} className="flex items-center gap-2 text-[12px]">
                <span className="w-28 truncate muted" title={dn}>{dn}</span>
                <div className="flex-1"><FwBar value={pctOf(d.mapped, d.controls)} color={f.color} label={t('cmp.domainOf', { name: dn, m: d.mapped, c: d.controls })} /></div>
                <span className="num text-[11.5px] w-10 text-end">{d.mapped}/{d.controls}</span>
              </li>
            );
          })}
        </ul>
        <Link to="/frameworks/$id" params={{ id: f.id }} className="btn btn-secondary w-full mt-4" data-testid="cmp-fw-open">
          {t('cmp.fw.open')}<ArrowRight className="ic flip-rtl" aria-hidden />
        </Link>
      </div>
      <Modal open={confirm} onOpenChange={setConfirm} title={t('cmp.fw.deactivateT', { name })} description={t('cmp.fw.deactivateD')} closeLabel={t('common.cancel')}
        footer={<><Button variant="ghost" onClick={() => setConfirm(false)}>{t('common.cancel')}</Button><Button variant="primary" loading={busy} onClick={() => void toggle()} data-testid="cmp-fw-deactivate">{t('cmp.fw.deactivate')}</Button></>}>
        <p className="text-[13px]">{t('cmp.fw.deactivateBody')}</p>
      </Modal>
    </article>
  );
}

function AddFrameworkModal({ open, onOpenChange }: { open: boolean; onOpenChange: (o: boolean) => void }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [v, setV] = useState({ nameEn: '', nameAr: '', authorityEn: '', version: '', kind: 'regulatory' });
  const [tried, setTried] = useState(false);
  const [busy, setBusy] = useState(false);
  const set = (k: keyof typeof v) => (e: { target: { value: string } }) => setV((s) => ({ ...s, [k]: e.target.value }));
  const missing = { name: !v.nameEn.trim() && !v.nameAr.trim(), authority: !v.authorityEn.trim(), version: !v.version.trim() };
  const create = async () => {
    setTried(true);
    if (missing.name || missing.authority || missing.version) return;
    setBusy(true);
    try {
      const f = await api.post<FrameworkInfo>('/frameworks', {
        nameEn: v.nameEn.trim() || null, nameAr: v.nameAr.trim() || null, authorityEn: v.authorityEn.trim(), authorityAr: null, version: v.version.trim(), kind: v.kind,
      });
      toast.success(t('cmp.fw.created'));
      await qc.invalidateQueries({ queryKey: CMP_KEY });
      onOpenChange(false);
      await navigate({ to: '/frameworks/$id', params: { id: f.id } });
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  return (
    <Modal open={open} onOpenChange={onOpenChange} size="lg" title={<span className="flex items-center gap-3"><span className="tile t-gold"><Landmark className="ic" aria-hidden /></span>{t('cmp.fw.add')}</span>}
      description={t('cmp.fw.addD')} closeLabel={t('common.cancel')}
      footer={<><Button variant="ghost" onClick={() => onOpenChange(false)}>{t('common.cancel')}</Button><Button variant="primary" loading={busy} onClick={() => void create()} data-testid="cmp-add-save">{t('common.create')}</Button></>}>
      <div className="grid sm:grid-cols-2 gap-4" data-testid="cmp-add-modal">
        <Field label={t('cmp.f.nameEn')} required error={tried && missing.name ? t('cmp.err.name') : undefined}>
          {(id, d) => <Input id={id} aria-describedby={d} dir="ltr" value={v.nameEn} onChange={set('nameEn')} placeholder={t('cmp.f.nameEnPh')} data-testid="cmp-f-name-en" />}
        </Field>
        <Field label={t('cmp.f.nameAr')}>{(id) => <Input id={id} dir="rtl" value={v.nameAr} onChange={set('nameAr')} placeholder={t('cmp.f.nameArPh')} />}</Field>
        <Field label={t('cmp.f.authority')} required error={tried && missing.authority ? t('cmp.err.required') : undefined}>
          {(id, d) => <Input id={id} aria-describedby={d} value={v.authorityEn} onChange={set('authorityEn')} placeholder={t('cmp.f.authorityPh')} data-testid="cmp-f-authority" />}
        </Field>
        <Field label={t('cmp.f.version')} required error={tried && missing.version ? t('cmp.err.required') : undefined}>
          {(id, d) => <Input id={id} aria-describedby={d} dir="ltr" value={v.version} onChange={set('version')} placeholder="2.0" data-testid="cmp-f-version" />}
        </Field>
        <Field label={t('cmp.f.kind')}>
          {(id) => <Select id={id} value={v.kind} onChange={set('kind')} options={[{ value: 'regulatory', label: t('cmp.kind.regulatory') }, { value: 'internal', label: t('cmp.kind.internal') }]} />}
        </Field>
      </div>
      <p className="help mt-3">{t('cmp.fw.addHelp')}</p>
    </Modal>
  );
}
