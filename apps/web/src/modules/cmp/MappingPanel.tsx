import { useEffect, useState } from 'react';
import { Link } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { AlertTriangle, ArrowRight, Plus, Trash2 } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { AiLabel, Button, Combobox, Field, IconButton, Modal, RadioCards, Select, Textarea, toast } from '@epms/ui';
import { useApiErrorToast, useBilingual } from '../iam/lib';
import { DRAFT_SAVED_EVENT, type EditorPanelProps } from '../authoring/slots';
import { CMP_KEY, CoverageChip } from './lib';
import { ControlPicker } from './ControlPicker';
import type { ControlInfo, MappingImpact, MappingList, MappingRow, SuggestionRow } from './types';

/**
 * Editor "Mapping" tab (M15 §7.3, CMP-05/07): the clauses of this version mapped to framework controls, AI suggestions for this document with
 * their confidence, and "Map a clause". Owners map their own documents; Compliance maps any. Orphaned mappings (clause gone) are flagged.
 */
export function MappingPanel({ view }: EditorPanelProps) {
  const { t } = useTranslation();
  const bi = useBilingual();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const docId = view.document.id;
  const key = [...CMP_KEY, 'doc-mappings', docId, view.version.id];
  const list = useApiQuery<MappingList>(key, `/mappings?document=${docId}&version=${view.version.id}`);
  const sugg = useApiQuery<{ items: SuggestionRow[] }>([...CMP_KEY, 'suggestions'], '/mapping-suggestions?status=new', { enabled: !!list.data?.canMap, retry: false });
  const mine = (sugg.data?.items ?? []).filter((s) => s.documentId === docId && s.status === 'new' && s.canDecide);
  const [adding, setAdding] = useState(false);

  // Clause numbers move when the draft is saved: refresh the orphan flags.
  useEffect(() => {
    const on = () => void qc.invalidateQueries({ queryKey: key });
    window.addEventListener(DRAFT_SAVED_EVENT, on);
    return () => window.removeEventListener(DRAFT_SAVED_EVENT, on);
  }, [qc, docId, view.version.id]); // eslint-disable-line react-hooks/exhaustive-deps

  const act = async (work: () => Promise<unknown>, done: string) => {
    try { await work(); toast.success(done); await qc.invalidateQueries({ queryKey: CMP_KEY }); } catch (e) { onError(e); }
  };

  return (
    <div className="card-b flex flex-col gap-3" data-testid="cmp-mapping-panel">
      <p className="text-[12.5px] muted">{t('cmp.map.panelD')}</p>
      {list.isPending ? <div className="skeleton h-16 rounded-xl" /> : list.error ? <p className="text-[12.5px] c-danger">{t('cmp.map.loadErr')}</p> : (
        <>
          {list.data.items.length === 0 && mine.length === 0 && <p className="text-[12.5px] muted" data-testid="cmp-map-empty">{t('cmp.map.none')}</p>}
          {list.data.items.map((r) => <MappingCard key={r.mapping.id} r={r} onRemove={() => void act(() => api.delete(`/mappings/${r.mapping.id}`), t('cmp.map.removed', { code: r.mapping.controlCode, doc: r.documentCode }))}
            onCoverage={(c) => void act(() => api.patch(`/mappings/${r.mapping.id}`, { coverage: c }), t('cmp.map.updated'))} />)}
          {mine.map((s) => (
            <div key={s.id} className="p-3 rounded-xl border border-dashed border-[var(--border-strong)]" data-testid="cmp-map-suggestion" data-control={s.controlCode}>
              <div className="flex items-center gap-2 flex-wrap">
                {s.clauseNumber && <span className="clause-n">§{s.clauseNumber}</span>}<ArrowRight className="ic muted flip-rtl" aria-hidden />
                <span className="tag" dir="ltr">{s.controlCode}</span>
              </div>
              <div className="text-[12px] text-2 mt-1.5">{bi(s.controlTitleEn, s.controlTitleAr)}</div>
              <div className="flex items-center gap-2 mt-2">
                <AiLabel><span className="num">{Math.round(s.confidence)}%</span></AiLabel>
                <div className="flex-1" />
                <Button variant="ghost" size="sm" onClick={() => void act(() => api.post(`/mapping-suggestions/${s.id}/dismiss`), t('cmp.ai.dismissed'))}>{t('cmp.ai.dismissShort')}</Button>
                <Button variant="success" size="sm" onClick={() => void act(() => api.post(`/mapping-suggestions/${s.id}/accept`), t('cmp.ai.accepted'))} data-testid="cmp-map-accept">{t('cmp.ai.acceptShort')}</Button>
              </div>
            </div>
          ))}
          {list.data.canMap && <Button variant="secondary" size="sm" icon={<Plus />} onClick={() => setAdding(true)} data-testid="cmp-map-add">{t('cmp.map.add')}</Button>}
        </>
      )}
      <AddMappingModal open={adding} onOpenChange={setAdding} documentId={docId}
        clauses={view.clauses.filter((c) => !c.isHeading).map((c) => ({ key: c.stableKey, number: c.number, text: c.textPlain }))} />
    </div>
  );
}

function MappingCard({ r, onRemove, onCoverage }: { r: MappingRow; onRemove: () => void; onCoverage: (c: 'full' | 'partial') => void }) {
  const { t } = useTranslation();
  const bi = useBilingual();
  const m = r.mapping;
  return (
    <div className={`p-3 rounded-xl border ${r.orphaned ? 'border-[var(--danger)]' : 'border-[var(--border)]'}`} data-testid="cmp-map-card" data-control={m.controlCode} data-orphaned={r.orphaned}>
      <div className="flex items-center gap-2 flex-wrap">
        <span className="clause-n">{m.clauseNumber ? `§${m.clauseNumber}` : t('cmp.map.wholeDoc')}</span>
        <ArrowRight className="ic muted flip-rtl" aria-hidden />
        <Link to="/controls/$code" params={{ code: m.controlCode }} className="tag hover:underline" dir="ltr">{m.controlCode}</Link>
        <span className="ms-auto"><CoverageChip level={m.coverage} /></span>
      </div>
      <div className="text-[12px] text-2 mt-1.5">{bi(m.controlTitleEn, m.controlTitleAr)}</div>
      {r.orphaned && <div className="flex items-center gap-1.5 text-[12px] c-danger mt-1.5" data-testid="cmp-map-orphaned"><AlertTriangle className="ic" aria-hidden />{t('cmp.map.orphaned')}</div>}
      {m.aiSuggested && <div className="mt-1.5"><AiLabel>{t('cmp.map.ai')}</AiLabel></div>}
      {r.canEdit && (
        <div className="flex items-center gap-2 mt-2">
          <Select className="input-sm w-auto" aria-label={t('cmp.map.coverageOf', { code: m.controlCode })} value={m.coverage} onChange={(e) => onCoverage(e.target.value as 'full' | 'partial')}
            options={[{ value: 'full', label: t('cmp.cov.full') }, { value: 'partial', label: t('cmp.cov.partial') }]} />
          <div className="flex-1" />
          <IconButton label={t('cmp.map.removeOf', { code: m.controlCode, doc: r.documentCode })} tone="danger" onClick={onRemove} data-testid="cmp-map-remove"><Trash2 className="ic" aria-hidden /></IconButton>
        </div>
      )}
    </div>
  );
}

interface DocOption { id: string; code: string; titleEn: string | null; titleAr: string | null }

/**
 * "Map a clause" (M15 §7.6): clause (or the whole document) → control, Full/Partial, note. From the editor the document is fixed and the clauses come
 * from the draft; from a control page the control is fixed and the user picks a document, whose clauses come from the API.
 */
export function AddMappingModal({ open, onOpenChange, documentId, clauses, control: fixedControl }: {
  open: boolean; onOpenChange: (o: boolean) => void; documentId?: string; clauses?: { key: string; number: string; text: string }[]; control?: ControlInfo;
}) {
  const { t } = useTranslation();
  const bi = useBilingual();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [doc, setDoc] = useState<DocOption | null>(null);
  const [docQuery, setDocQuery] = useState('');
  const [clause, setClause] = useState('');
  const [picked, setPicked] = useState<ControlInfo | null>(null);
  const [coverage, setCoverage] = useState<'full' | 'partial'>('full');
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState(false);
  const docId = documentId ?? doc?.id ?? null;
  const control = fixedControl ?? picked;
  const docs = useApiQuery<{ items: DocOption[] }>(['lib', 'documents', 'map', docQuery], `/lib/documents?limit=20${docQuery ? `&q=${encodeURIComponent(docQuery)}` : ''}`,
    { enabled: open && !documentId });
  const remote = useApiQuery<{ items: { key: string; number: string; text: string }[] }>([...CMP_KEY, 'clauses', docId ?? ''], `/mappings/clauses?document=${docId ?? ''}`,
    { enabled: open && !clauses && !!docId });
  const clauseList = clauses ?? remote.data?.items ?? [];
  const save = async () => {
    if (!control || !docId) return;
    setBusy(true);
    try {
      await api.post('/mappings', { documentId: docId, controlId: control.id, clauseKey: clause || null, coverage, note: note.trim() || null, externalRefs: [] });
      toast.success(t('cmp.map.added', { code: control.code }));
      await qc.invalidateQueries({ queryKey: CMP_KEY });
      setPicked(null); setClause(''); setNote(''); setDoc(null);
      onOpenChange(false);
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  return (
    <Modal open={open} onOpenChange={onOpenChange} title={t('cmp.map.add')} description={fixedControl ? t('cmp.map.addForControl', { code: fixedControl.code }) : t('cmp.map.addD')} closeLabel={t('common.cancel')}
      footer={<><Button variant="ghost" onClick={() => onOpenChange(false)}>{t('common.cancel')}</Button><Button variant="primary" loading={busy} disabled={!control || !docId} onClick={() => void save()} data-testid="cmp-map-save">{t('common.save')}</Button></>}>
      <div className="flex flex-col gap-4" data-testid="cmp-map-modal">
        {!documentId && (
          <Field label={t('cmp.ctl.document')} required>
            {(id) => <Combobox id={id} value={doc?.id ?? ''} onQueryChange={setDocQuery} placeholder={t('cmp.map.pickDoc')} searchPlaceholder={t('cmp.map.searchDoc')} emptyText={t('cmp.map.noDocs')}
              selectedLabel={doc ? `${doc.code} — ${bi(doc.titleEn, doc.titleAr)}` : undefined}
              options={(docs.data?.items ?? []).map((d) => ({ value: d.id, label: `${d.code} — ${bi(d.titleEn, d.titleAr)}` }))}
              onChange={(v) => { setDoc(docs.data?.items.find((d) => d.id === v) ?? null); setClause(''); }} />}
          </Field>
        )}
        <Field label={t('cmp.map.clause')}>
          {(id) => <Select id={id} value={clause} onChange={(e) => setClause(e.target.value)} disabled={!docId} data-testid="cmp-map-clause"
            options={[{ value: '', label: t('cmp.map.wholeDoc') }, ...clauseList.map((c) => ({ value: c.key, label: c.text.trim() ? `§${c.number} · ${c.text.slice(0, 70)}${c.text.length > 70 ? '…' : ''}` : `§${c.number}` }))]} />}
        </Field>
        {!fixedControl && <Field label={t('cmp.control')} required>{(id) => <ControlPicker id={id} value={picked} onChange={setPicked} />}</Field>}
        <RadioCards name="coverage" label={t('cmp.coverage')} value={coverage} onChange={(v) => setCoverage(v as 'full' | 'partial')} columns={2}
          options={[{ value: 'full', title: t('cmp.cov.full'), description: t('cmp.map.fullD') }, { value: 'partial', title: t('cmp.cov.partial'), description: t('cmp.map.partialD') }]} />
        <Field label={t('cmp.map.note')}>{(id) => <Textarea id={id} rows={2} value={note} onChange={(e) => setNote(e.target.value)} maxLength={500} />}</Field>
      </div>
    </Modal>
  );
}

/** Approval context (M15 §7.7): "Control mapping impact" chips, e.g. `CSC-1-4 · Partial → Full`, for what publishing this version would change. */
export function MappingImpactChips({ documentId }: { documentId: string }) {
  const { t } = useTranslation();
  const q = useApiQuery<{ items: MappingImpact[] }>([...CMP_KEY, 'impact', documentId], `/mappings/impact?document=${documentId}`, { retry: false });
  const items = q.data?.items ?? [];
  if (items.length === 0) return null;
  return (
    <div className="mt-4" data-testid="cmp-impact">
      <div className="font-semibold text-[13px] mb-2">{t('cmp.impact.title')}</div>
      <div className="flex flex-wrap gap-1.5">
        {items.map((i) => (
          <span key={`${i.frameworkShort}-${i.controlCode}`} className="tag" data-testid="cmp-impact-chip">
            <span className="id" dir="ltr">{i.controlCode}</span> · {t(`cmp.cov.${i.from}`)} <ArrowRight className="ic flip-rtl" aria-hidden /> {t(`cmp.cov.${i.to}`)}
          </span>
        ))}
      </div>
    </div>
  );
}
