import { useEffect, useRef, useState } from 'react';
import { KeyRound, Loader2, LogOut, Moon, Paperclip, ShieldCheck, Siren, Sun, Upload } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { Button, Card, Field, Input, PillTabs, ScreenState, Textarea, toast } from '@epms/ui';
import { useTheme } from '../../../lib/theme';
import { useFmt } from '../../adm/components';
import { CaseStatusChip, CaseStepper, EVIDENCE_ACCEPT, EvidenceRejected, PublicApiError, publicFetch, uploadEvidence } from '../lib';
import { ReportForm } from '../ReportForm';
import { ReceiptView } from '../ReportModal';
import type { Receipt, ReporterCase, SpeakUpInfo } from '../types';

const BASE = '/api/v1/public/speak-up';

/** Chrome shared by both public pages: tenant name, language and theme; no sign-in, no third-party assets. */
function SpeakUpShell({ title, children }: { title: string; children: (info: SpeakUpInfo) => React.ReactNode }) {
  const { t, i18n } = useTranslation();
  const theme = useTheme();
  const [info, setInfo] = useState<SpeakUpInfo | null | undefined>(undefined);
  const lang = i18n.language === 'ar' ? 'ar' : 'en';
  useEffect(() => { document.documentElement.dir = lang === 'ar' ? 'rtl' : 'ltr'; document.documentElement.lang = lang; }, [lang]);
  useEffect(() => { publicFetch<SpeakUpInfo>(`${BASE}/info`).then(setInfo).catch(() => setInfo(null)); }, []);
  const tenant = info ? (lang === 'ar' ? info.tenantAr : info.tenantEn) : '';
  useEffect(() => { document.title = tenant ? `${title} · ${tenant}` : title; }, [title, tenant]);
  return (
    <div className="min-h-screen bg-[var(--bg)]">
      <main className="max-w-[760px] mx-auto px-4 py-6 sm:py-10">
        <header className="flex flex-wrap items-center gap-3 mb-6">
          <span className="tile t-red"><Siren className="ic" aria-hidden /></span>
          <div className="flex-1 min-w-0"><div className="font-bold truncate">{tenant || t('vio.pub.brand')}</div><div className="text-[12.5px] muted">{t('vio.pub.brandSub')}</div></div>
          <PillTabs label={t('vio.pub.language')} value={lang} onChange={(v) => void i18n.changeLanguage(v)} items={[{ id: 'en', label: 'EN' }, { id: 'ar', label: 'العربية' }]} />
          <button type="button" className="icon-btn" aria-label={t('vio.pub.theme')} onClick={theme.toggle}>{theme.resolved === 'dark' ? <Sun className="ic" aria-hidden /> : <Moon className="ic" aria-hidden />}</button>
        </header>
        {info === undefined ? <Card><ScreenState kind="loading" /></Card>
          : info === null ? <Card><ScreenState kind="empty" title={t('vio.pub.unavailable')} description={t('vio.pub.unavailableD')} /></Card>
          : children(info)}
        <p className="text-[12px] muted mt-6 flex items-center gap-1.5"><ShieldCheck className="ic" aria-hidden />{t('vio.pub.privacy')}</p>
      </main>
    </div>
  );
}

/** Public report page (M16 §7.3): anyone with the link reports anonymously, with no account and no identity collected. */
export function PublicReportPage() {
  const { t } = useTranslation();
  const [receipt, setReceipt] = useState<Receipt | null>(null);
  return (
    <SpeakUpShell title={t('vio.pub.reportTitle')}>
      {(info) => !info.anonymousEnabled ? <Card><ScreenState kind="empty" title={t('vio.pub.anonOff')} description={t('vio.pub.anonOffD')} /></Card> : (
        <Card className="p-5 sm:p-6" data-testid="vio-pub-report">
          {receipt ? <ReceiptView receipt={receipt} /> : <>
            <h1 className="text-[20px] font-bold">{t('vio.pub.reportTitle')}</h1>
            <p className="muted text-[13.5px] mt-1 mb-5">{t('vio.pub.reportSub')}</p>
            <ReportForm isPublic forceAnonymous onDone={setReceipt} />
          </>}
          <p className="text-[13px] mt-5"><a className="link" href="/speak-up/follow-up">{t('vio.mine.followUp')}</a></p>
        </Card>
      )}
    </SpeakUpShell>
  );
}

/** Public follow-up (M16 §7.3): enter the case key, then see status, message the team and add evidence; nothing else of the case. */
export function FollowUpPage() {
  const { t, i18n } = useTranslation();
  const fmt = useFmt();
  const [key, setKey] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [c, setCase] = useState<ReporterCase | null | undefined>(undefined);
  const [message, setMessage] = useState('');
  const fileInput = useRef<HTMLInputElement>(null);

  const load = () => publicFetch<ReporterCase>(`${BASE}/case`, 'GET', undefined, i18n.language).then(setCase).catch(() => setCase(null));
  // A live session (the cookie survives a reload for 30 minutes) opens straight into the case.
  useEffect(() => { void load(); }, [i18n.language]); // eslint-disable-line react-hooks/exhaustive-deps

  const fail = (e: unknown) => {
    if (e instanceof PublicApiError && e.code === 'case_key_attempts') setError(t('vio.pub.tooMany'));
    else if (e instanceof PublicApiError && (e.code === 'case_key_locked')) setError(t('vio.pub.locked'));
    else if (e instanceof PublicApiError && e.status === 404) setError(t('vio.pub.badKey'));
    else setError(t('dk.toastErr'));
  };
  const open = async () => {
    setError(null);
    if (!key.trim()) { setError(t('vio.pub.keyReq')); return; }
    setBusy(true);
    try { await publicFetch(`${BASE}/session`, 'POST', { key: key.trim() }); setKey(''); await load(); } catch (e) { fail(e); } finally { setBusy(false); }
  };
  const leave = async () => { await publicFetch(`${BASE}/session`, 'DELETE').catch(() => undefined); setCase(null); };
  const send = async () => {
    if (!message.trim()) return;
    setBusy(true);
    try { await publicFetch(`${BASE}/case/messages`, 'POST', { body: message.trim() }); setMessage(''); toast.success(t('vio.case.sent')); await load(); }
    catch (e) { if (e instanceof PublicApiError && e.status === 401) setCase(null); else toast.error(t('dk.toastErr')); } finally { setBusy(false); }
  };
  const addFiles = async (files: FileList | null) => {
    const list = Array.from(files ?? []);
    if (list.length === 0) return;
    setBusy(true);
    try {
      const ids = [];
      for (const f of list) ids.push(await uploadEvidence(f, BASE, true));
      await publicFetch(`${BASE}/case/evidence`, 'POST', { fileIds: ids });
      toast.success(t('vio.case.evidenceAdded')); await load();
    } catch (e) { toast.error(t(e instanceof EvidenceRejected && e.reason === 'metadata_not_removable' ? 'vio.form.metadataRefused' : 'vio.pub.uploadFailed')); } finally { setBusy(false); }
  };

  return (
    <SpeakUpShell title={t('vio.pub.followTitle')}>
      {() => c === undefined ? <Card><ScreenState kind="loading" /></Card> : !c ? (
        <Card className="p-5 sm:p-6" data-testid="vio-pub-key">
          <h1 className="text-[20px] font-bold flex items-center gap-2"><KeyRound className="ic" aria-hidden />{t('vio.pub.followTitle')}</h1>
          <p className="muted text-[13.5px] mt-1 mb-5">{t('vio.pub.followSub')}</p>
          <form className="flex flex-col sm:flex-row gap-3 sm:items-end" onSubmit={(e) => { e.preventDefault(); void open(); }}>
            <div className="flex-1"><Field label={t('vio.col.key')} error={error ?? undefined}>
              {(id, d) => <Input id={id} aria-describedby={d} dir="ltr" autoComplete="off" spellCheck={false} className="font-mono tracking-widest uppercase"
                value={key} onChange={(e) => setKey(e.target.value)} placeholder="VC-XXXX-XXXX" invalid={!!error} data-testid="vio-pub-key-input" />}
            </Field></div>
            <Button type="submit" variant="primary" disabled={busy} data-testid="vio-pub-open">{busy ? <Loader2 className="ic animate-spin" aria-hidden /> : null}{t('vio.pub.open')}</Button>
          </form>
          <p className="text-[13px] mt-5"><a className="link" href="/speak-up/report">{t('vio.pub.newReport')}</a></p>
        </Card>
      ) : (
        <div className="flex flex-col gap-4" data-testid="vio-pub-case" data-status={c.status}>
          <Card className="p-5">
            <div className="flex flex-wrap items-center gap-2">
              <h1 className="text-[18px] font-bold font-mono" dir="ltr">{t('vio.pub.keyMasked', { hint: c.keyHint })}</h1>
              <CaseStatusChip status={c.status} />
              <span className="flex-1" />
              <Button size="sm" variant="ghost" onClick={() => void leave()} data-testid="vio-pub-leave"><LogOut className="ic rtl:rotate-180" aria-hidden />{t('vio.pub.leave')}</Button>
            </div>
            <p className="text-[13px] muted mt-1">{i18n.language === 'ar' ? c.categoryAr : c.categoryEn}{c.documentCode ? <> · <span dir="ltr">{c.documentCode}</span></> : null} · {t('vio.case.opened', { date: fmt.dateOf(c.openedAt) })}</p>
            <div className="mt-4"><CaseStepper steps={c.steps} current={c.status} label={t('vio.case.progress')} /></div>
          </Card>
          <Card className="p-5">
            <h2 className="font-semibold mb-3">{t('vio.pub.messages')}</h2>
            <div className="flex flex-col gap-3" role="log" aria-label={t('vio.pub.messages')} data-testid="vio-pub-thread">
              {c.messages.length === 0 && <p className="muted text-[13px]">{t('vio.case.noMessages')}</p>}
              {c.messages.map((m) => (
                <div key={m.id} className={m.side === 'reporter' ? 'chat-u' : 'chat-a'} data-testid="vio-pub-msg" data-side={m.side}>
                  <div className="text-[11.5px] opacity-80 mb-1">{m.side === 'reporter' ? t('vio.pub.you') : t('vio.side.team')} · {fmt.dateTime(m.at)}</div>
                  <div className="whitespace-pre-wrap text-[13.5px]" dir="auto">{m.body}</div>
                </div>
              ))}
            </div>
            {!c.status.startsWith('closed') && (
              <div className="mt-4 flex flex-col gap-2">
                <Textarea rows={3} maxLength={10_000} value={message} onChange={(e) => setMessage(e.target.value)} aria-label={t('vio.pub.messagePh')} placeholder={t('vio.pub.messagePh')} data-testid="vio-pub-message" />
                <div className="flex flex-wrap justify-end gap-2">
                  <Button size="sm" disabled={busy} onClick={() => fileInput.current?.click()} data-testid="vio-pub-add-evidence"><Upload className="ic" aria-hidden />{t('vio.pub.addEvidence')}</Button>
                  <Button size="sm" variant="primary" disabled={busy || !message.trim()} onClick={() => void send()} data-testid="vio-pub-send">{t('vio.case.send')}</Button>
                </div>
                <p className="text-[12px] muted">{t('vio.form.evidenceHelp')}</p>
                <input ref={fileInput} type="file" multiple accept={EVIDENCE_ACCEPT} className="sr-only" tabIndex={-1} aria-hidden data-testid="vio-pub-file" onChange={(e) => { void addFiles(e.target.files); e.target.value = ''; }} />
              </div>
            )}
          </Card>
          {c.evidence.length > 0 && (
            <Card className="p-5">
              <h2 className="font-semibold mb-3">{t('vio.pub.yourEvidence')}</h2>
              <ul className="flex flex-col gap-2 text-[13px]" data-testid="vio-pub-evidence">{c.evidence.map((e) => (
                <li key={e.id} className="flex items-center gap-2"><Paperclip className="ic muted" aria-hidden /><span dir="auto" className="flex-1 truncate">{e.name}</span><span className="muted">{fmt.dateOf(e.at)}</span></li>
              ))}</ul>
            </Card>
          )}
        </div>
      )}
    </SpeakUpShell>
  );
}
