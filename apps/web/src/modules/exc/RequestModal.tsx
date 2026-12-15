import { useEffect, useMemo, useState } from 'react';
import { useNavigate } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { Send } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { ApiError, api, useApiQuery } from '@epms/api-client';
import { Button, Checkbox, Combobox, Field, Input, Modal, Select, Skeleton, Textarea, toast } from '@epms/ui';
import { useApiErrorToast, useBilingual } from '../iam/lib';
import { EXC_KEY, RiskBadge } from './lib';
import type { ClauseOption, ExcDetail, ExcSettings } from './types';

interface DocOption { id: string; code: string; titleEn: string | null; titleAr: string | null }

const TITLE_MAX = 200, JUST_MAX = 4000, SCOPE_MAX = 1000;
/** "a; b, c" → ["a", "b", "c"] (Arabic separators too). */
const splitList = (s: string) => s.split(/[;,؛،\n]/).map((x) => x.trim()).filter(Boolean);
const todayIso = () => new Date().toISOString().slice(0, 10);

/**
 * New exception request (M14 §7.1, EXC-01…04): a published document and its clauses, title, justification, scope, compensating controls,
 * likelihood × impact with the live score, start date and a duration up to the tenant maximum. Submits straight into approval; one
 * Idempotency-Key per opened form, so a double click never files two requests.
 */
export function RequestModal({ open, onClose, initialDoc }: { open: boolean; onClose: () => void; initialDoc?: string }) {
  const { t, i18n } = useTranslation();
  const L = useBilingual();
  const qc = useQueryClient();
  const navigate = useNavigate();
  const onError = useApiErrorToast();
  const [key] = useState(() => crypto.randomUUID());
  const [docQuery, setDocQuery] = useState(initialDoc ?? '');
  const [doc, setDoc] = useState<DocOption | null>(null);
  const [docCode, setDocCode] = useState<string | null>(initialDoc ?? null);
  const [clauses, setClauses] = useState<string[]>([]);
  const [title, setTitle] = useState('');
  const [justification, setJustification] = useState('');
  const [scope, setScope] = useState('');
  const [controls, setControls] = useState('');
  const [l, setL] = useState(3);
  const [i, setI] = useState(3);
  const [start, setStart] = useState(todayIso());
  const [months, setMonths] = useState('');
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);

  const settings = useApiQuery<ExcSettings>([...EXC_KEY, 'settings'], '/exceptions/settings', { enabled: open });
  const docs = useApiQuery<{ items: DocOption[] }>(['lib', 'documents', 'published', docQuery],
    `/lib/documents?status=published&limit=20${docQuery ? `&q=${encodeURIComponent(docQuery)}` : ''}`, { enabled: open });
  const lang = i18n.language === 'ar' ? 'ar' : 'en';
  const clauseQ = useApiQuery<{ items: ClauseOption[] }>([...EXC_KEY, 'clauses', docCode ?? '', lang],
    `/exceptions/documents/${encodeURIComponent(docCode ?? '')}/clauses?lang=${lang}`, { enabled: open && !!docCode });

  const options = useMemo(() => (docs.data?.items ?? []).map((d) => ({ value: d.code, label: `${d.code} — ${L(d.titleEn, d.titleAr)}` })), [docs.data, L]);
  const picked = doc ?? docs.data?.items.find((d) => d.code === docCode) ?? null;
  const levelText = (n: number) => t(`exc.scale.${n}`);

  const validate = () => {
    const e: Record<string, string> = {};
    if (!docCode) e.document = t('exc.req.err.document');
    if (!clauses.length) e.clauseKeys = t('exc.req.err.clauses');
    if (!title.trim()) e.title = t('exc.req.err.title');
    if (!justification.trim()) e.justification = t('exc.req.err.justification');
    if (!start) e.startDate = t('exc.req.err.start');
    if (!months) e.months = t('exc.req.err.months');
    setErrors(e);
    return Object.keys(e).length === 0;
  };

  // A field's error clears as soon as it is filled, not only on the next submit (FS-M14-1).
  useEffect(() => {
    setErrors((prev) => {
      const filled: Record<string, boolean> = {
        document: !!docCode, documentCode: !!docCode, clauseKeys: clauses.length > 0, title: !!title.trim(), titleEn: !!title.trim(),
        justification: !!justification.trim(), startDate: !!start, months: !!months,
      };
      const next = Object.fromEntries(Object.entries(prev).filter(([k]) => !filled[k]));
      return Object.keys(next).length === Object.keys(prev).length ? prev : next;
    });
  }, [docCode, clauses, title, justification, start, months]);

  const submit = async () => {
    if (!validate()) return;
    setBusy(true);
    const ar = /[؀-ۿ]/.test(title);
    try {
      const d = await api.post<ExcDetail>('/exceptions', {
        documentCode: docCode, clauseKeys: clauses, titleEn: ar ? null : title.trim(), titleAr: ar ? title.trim() : null, justification: justification.trim(),
        scopeText: scope.trim() || null, compensatingControls: splitList(controls), likelihood: l, impact: i, startDate: start, months: Number(months), submit: true,
      }, key);
      toast.success(t('exc.req.sent', { code: d.row.code }));
      void qc.invalidateQueries({ queryKey: EXC_KEY });
      onClose();
      void navigate({ to: '/exceptions/$code', params: { code: d.row.code } });
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fieldErrors).length) {
        const map: Record<string, string> = {};
        for (const [k, v] of Object.entries(err.fieldErrors)) map[k.charAt(0).toLowerCase() + k.slice(1)] = v[0] ?? '';
        setErrors(map);
      }
      onError(err);
    } finally {
      setBusy(false);
    }
  };

  const durations = settings.data?.durationChoices ?? [];
  return (
    <Modal open={open} onOpenChange={(o) => { if (!o) onClose(); }} size="lg" title={t('exc.req.title')} description={t('exc.req.sub')} closeLabel={t('hdr.close')}
      footer={<>
        <Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button>
        <Button onClick={() => void submit()} disabled={busy} data-testid="exc-submit"><Send className="ic" aria-hidden />{t('exc.req.submit')}</Button>
      </>}>
      <div className="flex flex-col gap-4" data-testid="exc-request-form">
        <div className="grid sm:grid-cols-2 gap-4">
          <Field label={t('exc.f.document')} required error={errors.document ?? errors.documentCode}>
            {(id, d) => (
              <Combobox id={id} aria-describedby={d} invalid={!!(errors.document ?? errors.documentCode)} options={options} value={docCode}
                selectedLabel={picked ? `${picked.code} — ${L(picked.titleEn, picked.titleAr)}` : docCode ?? undefined}
                onChange={(v) => { setDocCode(v || null); setDoc(docs.data?.items.find((x) => x.code === v) ?? null); setClauses([]); }}
                onQueryChange={setDocQuery} placeholder={t('exc.req.pickDoc')} searchPlaceholder={t('exc.req.searchDoc')} emptyText={t('exc.req.noDoc')} />
            )}
          </Field>
          <Field label={t('exc.f.clauses')} required error={errors.clauseKeys}>
            {(id, d) => (
              <div id={id} aria-describedby={d} role="group" aria-label={t('exc.f.clauses')} className="input !h-auto max-h-40 overflow-y-auto flex flex-col gap-1 py-2" data-testid="exc-clauses">
                {!docCode ? <span className="muted text-[12.5px]">{t('exc.req.clausesFirst')}</span>
                  : clauseQ.isPending ? <Skeleton className="h-5" />
                  : (clauseQ.data?.items ?? []).filter((c) => !c.heading).map((c) => (
                    <Checkbox key={c.stableKey} checked={clauses.includes(c.stableKey)} data-testid="exc-clause" data-key={c.stableKey} data-number={c.number}
                      onChange={(e) => setClauses((s) => (e.target.checked ? [...s, c.stableKey] : s.filter((x) => x !== c.stableKey)))}
                      label={<span className="text-[12.5px]"><span className="num font-semibold" dir="ltr">§{c.number}</span> <span dir="auto">{c.text}</span></span>} />
                  ))}
              </div>
            )}
          </Field>
        </div>
        <Field label={t('exc.f.title')} required error={errors.title ?? errors.titleEn}>
          {(id, d) => <Input id={id} aria-describedby={d} invalid={!!errors.title} maxLength={TITLE_MAX} value={title} onChange={(e) => setTitle(e.target.value)} placeholder={t('exc.req.titlePh')} dir="auto" data-testid="exc-title" />}
        </Field>
        <Field label={t('exc.f.justification')} required error={errors.justification}>
          {(id, d) => <Textarea id={id} aria-describedby={d} invalid={!!errors.justification} maxLength={JUST_MAX} rows={4} value={justification} onChange={(e) => setJustification(e.target.value)} placeholder={t('exc.req.justPh')} dir="auto" data-testid="exc-justification" />}
        </Field>
        <div className="grid sm:grid-cols-2 gap-4">
          <Field label={t('exc.f.scope')} optionalLabel={t('common.optional')}>
            {(id) => <Input id={id} maxLength={SCOPE_MAX} value={scope} onChange={(e) => setScope(e.target.value)} placeholder={t('exc.req.scopePh')} dir="auto" />}
          </Field>
          <Field label={t('exc.f.controls')} optionalLabel={t('common.optional')} help={t('exc.req.controlsHelp')}>
            {(id, d) => <Input id={id} aria-describedby={d} value={controls} onChange={(e) => setControls(e.target.value)} placeholder={t('exc.req.controlsPh')} dir="auto" data-testid="exc-controls" />}
          </Field>
        </div>
        <div className="grid sm:grid-cols-[1fr_1fr_auto] gap-4 items-end">
          <Field label={`${t('exc.likelihood')} (1–5)`}>
            {(id) => <input id={id} type="range" min={1} max={5} step={1} value={l} onChange={(e) => setL(Number(e.target.value))} className="w-full accent-[var(--brand)]"
              aria-valuetext={t('exc.req.slider', { name: t('exc.likelihood'), n: l, level: levelText(l) })} data-testid="exc-likelihood" />}
          </Field>
          <Field label={`${t('exc.impact')} (1–5)`}>
            {(id) => <input id={id} type="range" min={1} max={5} step={1} value={i} onChange={(e) => setI(Number(e.target.value))} className="w-full accent-[var(--brand)]"
              aria-valuetext={t('exc.req.slider', { name: t('exc.impact'), n: i, level: levelText(i) })} data-testid="exc-impact" />}
          </Field>
          <RiskBadge likelihood={l} impact={i} />
        </div>
        <div className="grid sm:grid-cols-2 gap-4">
          <Field label={t('exc.f.start')} required error={errors.startDate}>
            {(id, d) => <Input id={id} aria-describedby={d} type="date" value={start} onChange={(e) => setStart(e.target.value)} invalid={!!errors.startDate} data-testid="exc-start" />}
          </Field>
          <Field label={t('exc.f.duration')} required error={errors.months} help={settings.data ? t('exc.req.maxHelp', { n: settings.data.maxMonths }) : undefined}>
            {(id, d) => (
              <Select id={id} aria-describedby={d} invalid={!!errors.months} value={months} onChange={(e) => setMonths(e.target.value)} data-testid="exc-months"
                options={[{ value: '', label: t('wf.select') }, ...durations.map((m) => ({ value: String(m), label: t('exc.months', { count: m }) }))]} />
            )}
          </Field>
        </div>
      </div>
    </Modal>
  );
}
