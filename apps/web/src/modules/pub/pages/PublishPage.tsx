import { useEffect, useMemo, useState } from 'react';
import { Link, useNavigate, useParams } from '@tanstack/react-router';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle, ArrowLeft, ArrowRight, BadgeCheck, Bell, CalendarCheck, CalendarClock, CheckCircle2, Languages, ListChecks, Loader2, Plus, Send, Users, X, Zap,
} from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { ApiError, api, useApiQuery } from '@epms/api-client';
import {
  Button, Callout, Card, Chart, Checkbox, Chip, Field, IconButton, Input, Popover, ScreenState, Select, Skeleton, Stepper, Switch, Tooltip, toast,
  type ChartTheme,
} from '@epms/ui';
import { Page } from '../../../pages/system';
import { useBilingual, useApiErrorToast } from '../../iam/lib';
import { useFmt } from '../../adm/components';
import { PeoplePicker } from '../../authoring/components';
import type { DocumentDetail } from '../../lib/types';
import { ATTRS, FREQUENCIES, MASS_THRESHOLD, PUB_KEY, RESTRICTED_ATTRS, attrOptions, emptyLine, lineComplete, ltr, nextDay, signed, useNum } from '../lib';
import type { AudienceLine, AudiencePreview, PublicationInfo, PublishDraft, PublishResponse, ValidationResult } from '../types';

const STEPS = ['timing', 'audience', 'attestation', 'review'] as const;

/** Label of a publish blocker code ("translation_not_current:ar", "review_date_missing"). */
export function usePubBlocker() {
  const { t } = useTranslation();
  return (code: string) => {
    const [k, arg] = code.split(':');
    return t(`pub.blk.${k}`, { lang: arg ? t(`lang.${arg}`) : '' });
  };
}

function useDebounced<T>(value: T, ms: number) {
  const [v, setV] = useState(value);
  useEffect(() => { const h = setTimeout(() => setV(value), ms); return () => clearTimeout(h); }, [value, ms]);
  return v;
}

/** Publish wizard (M09 §7.1): Timing → Audience → Attestation → Review & confirm, then the done state. */
export function PublishPage() {
  const { t } = useTranslation();
  const { code } = useParams({ from: '/documents/$code/publish' });
  const doc = useApiQuery<DocumentDetail>(['lib', 'doc', code], `/lib/documents/${encodeURIComponent(code)}`, { retry: (n, e) => e.status !== 404 && n < 2 });
  const id = doc.data?.document.id;
  // Loaded once: after a publish there is nothing left to publish (409), and a refetch must not replace the done screen.
  const draft = useApiQuery<PublishDraft>([...PUB_KEY, 'draft', id], `/pub/documents/${id}/publish-draft`,
    { enabled: !!id, retry: false, staleTime: Infinity, refetchOnWindowFocus: false, refetchOnMount: 'always' });
  const error = doc.error ?? draft.error;
  if (error) {
    return (
      <Page><Card className="mt-6 max-w-xl mx-auto">
        {error.status === 409
          ? <ScreenState kind="empty" title={t('pub.w.nothing')} description={t('pub.w.nothingD')} action={<Link to="/documents/$code" params={{ code }} className="btn btn-primary">{t('pub.w.backToDoc')}</Link>} />
          : error.status === 403 ? <ScreenState kind="forbidden" /> : error.status === 404 ? <ScreenState kind="notFound" />
            : <ScreenState kind="error" traceId={error.traceId} onRetry={() => { void doc.refetch(); void draft.refetch(); }} />}
      </Card></Page>
    );
  }
  if (!draft.data) return <Page><Card className="p-6"><Skeleton className="h-6 w-1/3" /><Skeleton className="h-10 w-full mt-6" /><Skeleton className="h-40 w-full mt-4" /></Card></Page>;
  return <Wizard d={draft.data} />;
}

function Wizard({ d }: { d: PublishDraft }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const num = useNum();
  const fmt = useFmt();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const blockerLabel = usePubBlocker();
  const restricted = d.document.classification === 'restricted';
  const major = (d.version.changeClass ?? 'major') !== 'minor';

  const [step, setStep] = useState(0);
  const [when, setWhen] = useState<'now' | 'scheduled'>('now');
  // A schedule starts tomorrow unless the version carries a later effective date (today's 08:00 may already be past).
  const [date, setDate] = useState(d.version.effectiveDate && d.version.effectiveDate > d.today ? d.version.effectiveDate : nextDay(d.today));
  const [time, setTime] = useState('08:00');
  const [silent, setSilent] = useState(false);
  const [rules, setRules] = useState<AudienceLine[]>(() => restricted ? d.defaults.rules.filter((r) => (RESTRICTED_ATTRS as readonly string[]).includes(r.attr)) : d.defaults.rules);
  const [dynamic, setDynamic] = useState(d.previous?.dynamic ?? true);
  const [people, setPeople] = useState<Record<string, string>>({});
  const [required, setRequired] = useState(d.defaults.attestationRequired);
  const [dueDays, setDueDays] = useState(d.defaults.dueDays);
  const [frequency, setFrequency] = useState(d.defaults.frequency);
  const [months, setMonths] = useState(d.defaults.frequencyMonths);
  const [campaign, setCampaign] = useState('');
  const [scroll, setScroll] = useState(true);
  const [reading, setReading] = useState(true);
  const [minutes, setMinutes] = useState(Math.max(1, Math.round(d.defaults.readingSeconds / 60)));
  const [attachments, setAttachments] = useState(false);
  const [confirmMass, setConfirmMass] = useState(false);
  const [blockers, setBlockers] = useState<string[] | null>(null);
  const [checked, setChecked] = useState<ValidationResult | null>(null);
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState<PublishResponse | null>(null);
  const [key] = useState(() => crypto.randomUUID());

  // Live count (debounced 300 ms): only complete lines are sent, so a half-built row doesn't zero the panel.
  const complete = rules.filter(lineComplete);
  const debounced = useDebounced(JSON.stringify(complete), 300);
  const preview = useQuery<AudiencePreview, ApiError>({
    queryKey: [...PUB_KEY, 'preview', d.document.id, debounced],
    queryFn: () => api.post<AudiencePreview>('/pub/audience/preview', { rules: JSON.parse(debounced), dynamic, documentId: d.document.id }),
    placeholderData: (p) => p,
    retry: false,
  });
  const count = preview.data?.total ?? 0;
  const deltas = new Map(complete.map((l, i) => [l, preview.data?.perRule[i]?.delta]));

  const translationBlocked = !d.translation.allowed && d.translation.blockingLanguages.length > 0;
  const body = () => ({
    versionId: d.version.id, when, effectiveDate: when === 'scheduled' ? date : null, effectiveTime: when === 'scheduled' ? time : null, silent,
    audience: { rules: complete, dynamic },
    attestation: {
      required, dueDays, frequency, frequencyMonths: frequency === 'every_n_months' ? months : null,
      readProof: { scrollToEnd: scroll, minReadingSeconds: reading ? minutes * 60 : null, openAttachments: attachments }, quizRequired: !!d.quiz && required,
      campaignId: campaign || null,
    },
  });

  const validate = async () => {
    setBusy(true); setBlockers(null);
    try {
      const r = await api.post<ValidationResult>('/pub/validate', body());
      setChecked(r); setStep(3);
    } catch (e) {
      if (e instanceof ApiError && e.status === 422) {
        const list = e.fieldErrors.blockers ?? [e.code];
        setBlockers(list);
        // Send the admin to the step that owns the first problem.
        const first = list[0] ?? '';
        setStep(first.startsWith('audience') || first === 'restricted_requires_explicit' ? 1 : first.startsWith('due_days') || first.startsWith('frequency') || first === 'attestation_mandatory' ? 2 : 0);
      } else onError(e);
    } finally { setBusy(false); }
  };

  const publish = async () => {
    setBusy(true);
    try {
      const r = await api.post<PublishResponse>('/pub/publications', { ...body(), massConfirm: count > MASS_THRESHOLD ? count : null }, key);
      setDone(r);
      void qc.invalidateQueries({ queryKey: ['lib'] });
      void qc.invalidateQueries({ queryKey: PUB_KEY, predicate: (q) => q.queryKey[1] !== 'draft' });
    } catch (e) {
      if (e instanceof ApiError && e.status === 422) { setBlockers(e.fieldErrors.blockers ?? [e.code]); toast.error(t('pub.w.blocked')); }
      else onError(e);
    } finally { setBusy(false); }
  };

  const next = () => {
    if (step === 2) void validate();
    else setStep(step + 1);
  };
  const nextDisabled = step === 0 ? translationBlocked || (when === 'scheduled' && !date)
    : step === 1 ? (required && count === 0) || preview.isError || rules.some((r) => !lineComplete(r))
      : step === 2 ? required && (dueDays < 1 || dueDays > 365) : false;

  const title = L(d.document.titleEn, d.document.titleAr);
  if (done) return <Done d={d} done={done} count={count} />;

  return (
    <Page><div className="max-w-[1200px] mx-auto">
      <div className="page-h">
        <div>
          <h1 className="page-title">{t('pub.w.title')}</h1>
          <div className="page-sub"><span dir="ltr">{`${d.document.code} · ${d.version.label ?? ""}`}</span> · {title}</div>
        </div>
        <Chip tone="sky">{t('status.approved')}</Chip>
      </div>
      <Card data-testid="publish-wizard">
        <Stepper label={t('pub.w.steps')} current={step} steps={STEPS.map((s) => <span key={s} className="hidden sm:inline">{t(`pub.w.s.${s}`)}</span>)} />
        {blockers && blockers.length > 0 && (
          <div className="px-6 pt-5" data-testid="pub-blockers"><Callout icon={<AlertTriangle className="c-danger" />}>
            <div className="font-semibold text-[13px]">{t('pub.w.blockers', { count: blockers.length })}</div>
            <ul className="list-disc ps-5 text-[12.5px] mt-1">{blockers.map((b) => <li key={b} data-code={b}>{blockerLabel(b)}</li>)}</ul>
          </Callout></div>
        )}

        {step === 0 && (
          <div className="card-b !p-6 flex flex-col gap-5" data-testid="step-timing">
            <div className="grid sm:grid-cols-2 gap-3" role="radiogroup" aria-label={t('pub.w.s.timing')}>
              <OptionCard on={when === 'now'} onClick={() => setWhen('now')} tone="t-green" icon={<Zap className="ic" />} title={t('pub.w.now')} desc={t('pub.w.nowD')} testId="when-now" />
              <OptionCard on={when === 'scheduled'} onClick={() => setWhen('scheduled')} tone="t-sky" icon={<CalendarClock className="ic" />} title={t('pub.w.sched')} desc={t('pub.w.schedD')} testId="when-scheduled" />
            </div>
            {when === 'scheduled' && (
              <div className="grid sm:grid-cols-2 gap-4">
                <Field label={t('pub.w.effective')} required help={<HijriHint date={date} display={d.calendarDisplay} />}>
                  {(id, desc) => <Input id={id} aria-describedby={desc} type="date" min={d.today} value={date} onChange={(e) => setDate(e.target.value)} data-testid="pub-date" />}
                </Field>
                <Field label={t('pub.w.time')} help={t('pub.w.tz', { tz: d.timeZone })}>
                  {(id, desc) => <Input id={id} aria-describedby={desc} type="time" value={time} onChange={(e) => setTime(e.target.value)} data-testid="pub-time" />}
                </Field>
              </div>
            )}
            <div className="flex items-center gap-3 p-3 rounded-xl border border-[var(--border)]">
              {major
                ? <Tooltip content={t('pub.w.silentMajor')}><span tabIndex={0} className="flex-1"><Switch label={<SilentLabel />} checked={false} disabled data-testid="pub-silent" /></span></Tooltip>
                : <Switch className="flex-1" label={<SilentLabel />} checked={silent} onChange={(e) => setSilent(e.target.checked)} data-testid="pub-silent" />}
            </div>
            <TranslationBanner d={d} />
          </div>
        )}

        {step === 1 && (
          <div className="card-b !p-6" data-testid="step-audience">
            <div className="grid lg:grid-cols-[1fr_300px] gap-5">
              <div className="flex flex-col gap-3 min-w-0">
                <h2 className="font-bold">{t('pub.w.rules')}</h2>
                {restricted && <Callout icon={<AlertTriangle className="c-warning" />}><span data-testid="restricted-callout">{t('pub.w.restricted')}</span></Callout>}
                {rules.map((r, i) => (
                  <RuleRow key={i} index={i} line={r} restricted={restricted} d={d} delta={deltas.get(r)} people={people}
                    onPeople={(id, label) => setPeople((p) => ({ ...p, [id]: label }))}
                    onChange={(l) => setRules(rules.map((x, j) => (j === i ? l : x)))} onRemove={() => setRules(rules.filter((_, j) => j !== i))} />
                ))}
                <Button size="sm" variant="secondary" className="self-start" icon={<Plus />} onClick={() => setRules([...rules, emptyLine('include', restricted ? 'group' : 'org_unit')])} data-testid="add-rule">{t('pub.w.addRule')}</Button>
                <Switch className="mt-2" label={t('pub.w.dynamic')} checked={dynamic} onChange={(e) => setDynamic(e.target.checked)} data-testid="pub-dynamic" />
                {preview.isError && <Callout icon={<AlertTriangle className="c-danger" />}><span data-testid="audience-error">{t(`pub.err.${preview.error.code}`, { defaultValue: preview.error.message })}</span></Callout>}
              </div>
              <CountPanel preview={preview.data} loading={preview.isFetching && !preview.data} />
            </div>
          </div>
        )}

        {step === 2 && (
          <div className="card-b !p-6 flex flex-col gap-5" data-testid="step-attestation">
            {d.defaults.attestationMandatory
              ? <Tooltip content={t('pub.w.attMandatory')}><span tabIndex={0}><Switch label={<b>{t('pub.w.reqAtt')}</b>} checked disabled data-testid="pub-required" /></span></Tooltip>
              : <Switch label={<b>{t('pub.w.reqAtt')}</b>} checked={required} onChange={(e) => setRequired(e.target.checked)} data-testid="pub-required" />}
            {required && (
              <>
                <div className="grid sm:grid-cols-3 gap-4">
                  <Field label={t('pub.w.dueDays')} help={t('pub.w.dueHelp', { n: d.defaults.dueDays })}>
                    {(id, desc) => <Input id={id} aria-describedby={desc} type="number" min={1} max={365} value={dueDays} onChange={(e) => setDueDays(Number(e.target.value))} data-testid="pub-due" />}
                  </Field>
                  <Field label={t('pub.w.freq')}>
                    {(id) => (
                      <div className="flex gap-2">
                        <Select id={id} value={frequency} onChange={(e) => setFrequency(e.target.value)} data-testid="pub-frequency"
                          options={FREQUENCIES.map((f) => ({ value: f, label: f === 'every_n_months' ? t('pub.w.f.every_n_months', { n: months }) : t(`pub.w.f.${f}`) }))} />
                        {frequency === 'every_n_months' && <Input aria-label={t('pub.w.months')} className="w-20" type="number" min={1} max={60} value={months} onChange={(e) => setMonths(Number(e.target.value))} />}
                      </div>
                    )}
                  </Field>
                  <Field label={t('pub.w.campaign')}>
                    {(id) => <Select id={id} value={campaign} onChange={(e) => setCampaign(e.target.value)} data-testid="pub-campaign"
                      options={[{ value: '', label: t('pub.w.none') }, ...d.campaigns.map((c) => ({ value: c.id, label: L(c.nameEn, c.nameAr) }))]} />}
                  </Field>
                </div>
                <div>
                  <h3 className="font-semibold mb-2">{t('pub.w.proof')}</h3>
                  <div className="grid sm:grid-cols-3 gap-3">
                    <ProofCard on={scroll} onChange={setScroll} title={t('pub.w.scroll')} desc={t('pub.w.scrollD')} testId="proof-scroll" />
                    <ProofCard on={reading} onChange={setReading} title={t('pub.w.reading')} testId="proof-reading"
                      desc={<span className="flex items-center gap-1.5">{t('pub.w.readingD')}<Input aria-label={t('pub.w.minutes')} inputSize="sm" className="w-16" type="number" min={1} max={120} value={minutes} disabled={!reading} onChange={(e) => setMinutes(Math.max(1, Number(e.target.value)))} data-testid="pub-minutes" />{t('pub.w.min')}</span>} />
                    <ProofCard on={attachments} onChange={setAttachments} disabled={d.defaults.attachments === 0} title={t('pub.w.attach')}
                      desc={d.defaults.attachments === 0 ? t('pub.w.noAttach') : t('pub.w.attachD', { count: d.defaults.attachments })} testId="proof-attach" />
                  </div>
                </div>
                <div className="flex items-center gap-3 p-3 rounded-xl border border-[var(--border)]" data-testid="quiz-row">
                  <span className="tile sm t-violet"><ListChecks className="ic" aria-hidden /></span>
                  <div className="flex-1">
                    <div className="font-semibold text-[13px]">{t('pub.w.quiz')}</div>
                    <div className="text-[12px] muted">{d.quiz ? t('pub.w.quizD', { q: d.quiz.questions, pass: d.quiz.passMark, attempts: d.quiz.attempts }) : t('pub.w.noQuiz')}</div>
                  </div>
                </div>
              </>
            )}
          </div>
        )}

        {step === 3 && checked && (
          <div className="card-b !p-6 flex flex-col gap-4" data-testid="step-review">
            <div className="grid sm:grid-cols-2 lg:grid-cols-4 gap-3">
              <SummaryTile icon={<CalendarCheck className="ic c-brand" />} label={t('pub.w.sm.when')} value={when === 'now' ? t('pub.w.now') : `${fmt.day(date)} · ${time}`} />
              <SummaryTile icon={<Users className="ic c-brand" />} label={t('pub.w.sm.aud')} value={num(checked.audienceCount)} testId="sum-audience" />
              <SummaryTile icon={<BadgeCheck className="ic c-brand" />} label={t('pub.w.sm.due')} value={required ? fmt.day(checked.acknowledgeBy) : t('pub.w.noAtt')} />
              <SummaryTile icon={<Bell className="ic c-brand" />} label={t('pub.w.sm.ch')} value={silent ? t('pub.w.silentShort') : d.channels.map((c) => t(`ntf.ch.${c}`)).join(' · ')} />
            </div>
            {checked.masterOnlyBanner && <Callout icon={<Languages className="c-warning" />}>{t('pub.w.trMaster', { lang: checked.bannerLanguages.map((l) => t(`lang.${l}`)).join(', ') })}</Callout>}
            {checked.audienceCount > MASS_THRESHOLD && (
              <div className="p-4 rounded-2xl border-2 border-[var(--warning)] bg-[var(--warning-soft)] flex gap-3" data-testid="mass-box">
                <AlertTriangle className="c-warning shrink-0 w-[22px] h-[22px]" aria-hidden />
                <div className="flex-1">
                  <div className="font-bold">{t('pub.w.massT', { n: num(MASS_THRESHOLD) })}</div>
                  <div className="text-[13px] mt-1">{d.current ? t('pub.w.massD', { n: num(checked.audienceCount), v: d.current.label }) : t('pub.w.massDFirst', { n: num(checked.audienceCount) })}</div>
                  <Checkbox className="mt-3 text-[13px] font-semibold" label={t('pub.w.massC', { n: num(checked.audienceCount) })} checked={confirmMass} onChange={(e) => setConfirmMass(e.target.checked)} data-testid="mass-confirm" />
                </div>
              </div>
            )}
          </div>
        )}

        <div className="sticky-bar">
          <Button variant="ghost" icon={<ArrowLeft className="flip-rtl" />} onClick={() => (step > 0 ? setStep(step - 1) : void navigate({ to: '/documents/$code', params: { code: d.document.code } }))} data-testid="pub-back">
            {step > 0 ? t('pub.w.back') : t('common.cancel')}
          </Button>
          {step < 3
            ? <Button variant="primary" icon={<ArrowRight className="flip-rtl" />} disabled={nextDisabled} loading={busy} onClick={next} data-testid="pub-next">{t('pub.w.next')}</Button>
            : <Button variant="success" icon={<Send className="flip-rtl" />} loading={busy} disabled={!checked || (checked.audienceCount > MASS_THRESHOLD && !confirmMass)} onClick={() => void publish()} data-testid="pub-submit">
              {when === 'now' ? t('pub.w.pubNow') : t('pub.w.schedule')}
            </Button>}
        </div>
      </Card>
      <span className="sr-only" aria-live="polite">{step === 1 ? t('pub.w.countLive', { n: num(count) }) : ''}</span>
    </div></Page>
  );
}

function SilentLabel() {
  const { t } = useTranslation();
  return <span><span className="block font-semibold text-[13.5px]">{t('pub.w.silent')}</span><span className="block text-[12px] muted">{t('pub.w.silentD')}</span></span>;
}

function OptionCard({ on, onClick, tone, icon, title, desc, testId }: { on: boolean; onClick: () => void; tone: string; icon: React.ReactNode; title: string; desc: string; testId: string }) {
  return (
    <button type="button" role="radio" aria-checked={on} className={`option-card text-start${on ? ' on' : ''}`} onClick={onClick} data-testid={testId}>
      <span className={`tile ${tone}`} aria-hidden>{icon}</span>
      <span className="block font-bold mt-3">{title}</span>
      <span className="block text-[12.5px] muted">{desc}</span>
    </button>
  );
}

function ProofCard({ on, onChange, title, desc, disabled, testId }: { on: boolean; onChange: (v: boolean) => void; title: string; desc: React.ReactNode; disabled?: boolean; testId: string }) {
  return (
    <div className={`option-card !p-3 flex items-start gap-3${on && !disabled ? ' on' : ''}${disabled ? ' opacity-60' : ''}`} data-testid={testId}>
      <Checkbox label={<span className="sr-only">{title}</span>} checked={on && !disabled} disabled={disabled} onChange={(e) => onChange(e.target.checked)} />
      <div className="min-w-0"><div className="font-semibold text-[13px]">{title}</div><div className="text-[12px] muted">{desc}</div></div>
    </div>
  );
}

function SummaryTile({ icon, label, value, testId }: { icon: React.ReactNode; label: string; value: string; testId?: string }) {
  return (
    <div className="p-4 rounded-2xl bg-[var(--surface-2)]" data-testid={testId}>
      <span aria-hidden>{icon}</span>
      <div className="text-[12px] muted mt-2">{label}</div>
      <div className="font-bold text-[15px] num">{value}</div>
    </div>
  );
}

/** Hijri equivalent of the effective date when the tenant shows both calendars (the server formats it with the tenant calendar). */
function HijriHint({ date, display }: { date: string; display: string }) {
  const { i18n } = useTranslation();
  const lang = i18n.language === 'ar' ? 'ar' : 'en';
  const q = useApiQuery<{ label: string }>([...PUB_KEY, 'date', date, lang], `/pub/date-label?date=${date}&lang=${lang}`, { enabled: display === 'both' && !!date });
  return display === 'both' && q.data ? <span data-testid="hijri-hint">{q.data.label}</span> : null;
}

function TranslationBanner({ d }: { d: PublishDraft }) {
  const { t } = useTranslation();
  const langs = (l: string[]) => l.map((x) => t(`lang.${x}`)).join(', ');
  if (!d.translation.allowed && d.translation.blockingLanguages.length > 0)
    return <div className="flex items-center gap-2 p-3 rounded-xl bg-[var(--danger-soft)] text-[13px]" data-testid="tr-blocked"><Languages className="ic c-danger" aria-hidden />{t('pub.w.trBlocked', { lang: langs(d.translation.blockingLanguages) })}</div>;
  if (d.translation.bannerLanguages.length > 0)
    return <div className="flex items-center gap-2 p-3 rounded-xl bg-[var(--warning-soft)] text-[13px]" data-testid="tr-master"><Languages className="ic c-warning" aria-hidden />{t('pub.w.trMaster', { lang: langs(d.translation.bannerLanguages) })}</div>;
  const others = d.document.languages.filter((l) => l !== d.document.masterLanguage);
  return <div className="flex items-center gap-2 p-3 rounded-xl bg-[var(--success-soft)] text-[13px]" data-testid="tr-ok"><Languages className="ic c-success" aria-hidden />{others.length ? t('pub.w.trOk', { lang: langs(others) }) : t('pub.w.trSingle')}</div>;
}

/** One include/exclude row: mode, attribute, "is", value chips with "+ Add", the live delta and remove. */
function RuleRow({ index, line, restricted, d, delta, people, onPeople, onChange, onRemove }: {
  index: number; line: AudienceLine; restricted: boolean; d: PublishDraft; delta: number | undefined; people: Record<string, string>;
  onPeople: (id: string, label: string) => void; onChange: (l: AudienceLine) => void; onRemove: () => void;
}) {
  const { t } = useTranslation();
  const L = useBilingual();
  const num = useNum();
  const [open, setOpen] = useState(false);
  const [filter, setFilter] = useState('');
  const attrs = restricted ? RESTRICTED_ATTRS : ATTRS;
  const options = useMemo(() => attrOptions(line.attr, d.options, L, t), [line.attr, d.options, L, t]);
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

const DONUT = ['#00ED64', '#C3E7FE', '#5EEAD4', '#E4C8FA', '#FCA5A5', '#FDE68A', '#A8B3BC'];

/** The teal count panel: big number and the department donut (top 6 + Other). */
function CountPanel({ preview, loading }: { preview: AudiencePreview | undefined; loading: boolean }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const num = useNum();
  const slices = useMemo(() => {
    const units = preview?.byOrgUnit ?? [];
    const top = units.slice(0, 6).map((u) => ({ name: u.unitCode ? L(u.nameEn, u.nameAr) : t('pub.w.noUnit'), value: u.count }));
    const rest = units.slice(6).reduce((s, u) => s + u.count, 0);
    return rest > 0 ? [...top, { name: t('pub.w.other'), value: rest }] : top;
  }, [preview, L, t]);
  const option = useMemo(() => (th: ChartTheme) => ({
    color: DONUT,
    tooltip: { trigger: 'item', valueFormatter: (v: number) => num(v) },
    legend: { show: false },
    series: [{ type: 'pie', radius: ['58%', '88%'], avoidLabelOverlap: true, label: { show: false }, itemStyle: { borderColor: '#001E2B', borderWidth: 2 }, data: slices }],
    textStyle: { fontFamily: th.font },
  }), [slices, num]);
  return (
    <div className="p-5 rounded-2xl text-white text-center self-start border border-[var(--border)]" style={{ background: '#001E2B' }} data-testid="count-panel">
      <div className="text-[12px] uppercase tracking-wide text-[#00ED64] font-semibold">{t('pub.w.count')}</div>
      {loading ? <Skeleton className="h-11 w-32 mx-auto mt-2 !bg-white/10" /> : <div className="text-[44px] font-bold leading-none mt-2 num" data-testid="audience-total">{num(preview?.total ?? 0)}</div>}
      <div className="text-[12px] text-[#A8B3BC] mt-1">{t('pub.w.people', { count: preview?.total ?? 0 })}</div>
      <div className="mt-4" data-testid="audience-donut">{slices.length > 0 && <Chart option={option} height={150} label={t('pub.w.byUnit')} />}</div>
      <div className="text-[11.5px] text-[#A8B3BC] mt-2">{t('pub.w.byUnit')}</div>
      <ul className="mt-3 grid grid-cols-1 gap-1 text-[12px] text-start" data-testid="audience-legend">
        {slices.map((s, i) => (
          <li key={s.name} className="flex items-center gap-2">
            <span className="w-2.5 h-2.5 rounded-full shrink-0" style={{ background: DONUT[i % DONUT.length] }} aria-hidden />
            <span className="flex-1 truncate text-[#E8EDEB]" dir="auto">{s.name}</span>
            <span className="num text-[#A8B3BC]">{num(s.value)}</span>
          </li>
        ))}
      </ul>
    </div>
  );
}

/** Done state: superseded, audit, notifications (polls the publication until materialisation and the announcement finish). */
function Done({ d, done, count }: { d: PublishDraft; done: PublishResponse; count: number }) {
  const { t } = useTranslation();
  const num = useNum();
  const scheduled = done.status === 'scheduled';
  const pub = useApiQuery<PublicationInfo>([...PUB_KEY, 'publication', done.publicationId], `/pub/publications/${done.publicationId}`, {
    enabled: !scheduled,
    refetchInterval: (q) => (q.state.data && !q.state.data.materialising ? false : 2000),
  });
  const sent = scheduled || (!!pub.data && !pub.data.materialising && pub.data.status === 'published');
  const tiles = scheduled
    ? [{ ok: true, label: t('pub.d.scheduledFor', { when: new Date(done.effectiveAt).toLocaleString() }) }, { ok: true, label: t('pub.d.audit') }, { ok: true, label: t('pub.d.cancellable') }]
    : [{ ok: true, label: done.supersededLabel ? t('pub.d.superseded', { v: done.supersededLabel }) : t('pub.d.first') }, { ok: true, label: t('pub.d.audit') },
      { ok: sent, label: sent ? t('pub.d.sent') : t('pub.d.sending') }];
  return (
    <Page><div className="max-w-[1200px] mx-auto">
      <Card className="p-10 text-center fade-in" data-testid="publish-done">
        <CheckCircle2 className="w-14 h-14 mx-auto c-success" aria-hidden />
        <h1 className="text-[24px] font-bold mt-2">{scheduled ? t('pub.d.scheduled') : t('pub.d.published')}</h1>
        <div className="muted mt-1">{scheduled ? t('pub.d.scheduledD', { code: ltr(d.document.code) }) : t('pub.d.publishedD', { count: done.audienceCount || count, n: num(done.audienceCount || count) })}</div>
        <div className="grid sm:grid-cols-3 gap-3 max-w-xl mx-auto mt-6 text-start">
          {tiles.map((x) => (
            <div key={x.label} className="p-3 rounded-xl bg-[var(--surface-2)] flex items-center gap-2" data-testid="done-tile" data-ok={x.ok}>
              {x.ok ? <CheckCircle2 className="ic c-success shrink-0" aria-hidden /> : <Loader2 className="ic c-warning shrink-0 animate-spin" aria-hidden />}
              <span className="text-[12.5px]">{x.label}</span>
            </div>
          ))}
        </div>
        <div className="flex gap-2 justify-center mt-6">
          <Link to="/documents/$code" params={{ code: d.document.code }} className="btn btn-secondary">{t('pub.d.toDocument')}</Link>
          <Link to="/$page" params={{ page: 'campaigns' }} className="btn btn-primary" data-testid="track-attestation">{t('pub.d.track')}</Link>
        </div>
      </Card>
    </div></Page>
  );
}
