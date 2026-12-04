import { useEffect, useRef, useState } from 'react';
import { useMutation, useQueryClient, type InfiniteData } from '@tanstack/react-query';
import { Download, FileUp, Plus, ShieldCheck, ShieldAlert } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, ApiError, headersFor, request, useApiList, useApiQuery, type FileStatus, type Page as ApiPage } from '@epms/api-client';
import { perm } from '@epms/permissions';
import { Button, Card, CardBody, CardHeader, Chip, Field, Input, ScreenState, Textarea, toast, type ChipTone } from '@epms/ui';
import { useSession } from '../lib/session';
import { Page } from './system';

interface Item { id: string; code: string; name: string; description: string | null; version: number; createdAt: string; pending?: boolean }
interface FileInfo { id: string; name: string; status: FileStatus; rejectReason: string | null; downloadUrl: string | null }
interface Verify { ok: boolean; checked: number; firstBrokenSeq: number | null }

const KEY = ['sample', 'items'];
const EICAR = 'X5O!P%@AP[4\\PZX54(P^)7CC)7}$EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*';
const FILE_TONE: Record<FileStatus, ChipTone> = { pending: 'grey', quarantined: 'amber', clean: 'green', rejected: 'red' };

function CreateForm() {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const [code, setCode] = useState('');
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [errors, setErrors] = useState<Record<string, string[]>>({});
  const create = useMutation<Item, ApiError, { code: string; name: string; description: string | null }, { prev?: InfiniteData<ApiPage<Item>> }>({
    mutationFn: (body) => api.post<Item>('/sample/items', body),
    // Optimistic create: the row appears at once and is replaced (or removed) when the server answers.
    onMutate: async (body) => {
      await qc.cancelQueries({ queryKey: KEY });
      const prev = qc.getQueriesData<InfiniteData<ApiPage<Item>>>({ queryKey: KEY })[0]?.[1];
      qc.setQueriesData<InfiniteData<ApiPage<Item>>>({ queryKey: KEY }, (d) => d && {
        ...d, pages: d.pages.map((p, i) => (i === 0 ? { ...p, items: [{ id: `tmp-${body.code}`, ...body, code: body.code.toUpperCase(), version: 1, createdAt: new Date().toISOString(), pending: true }, ...p.items] } : p)),
      });
      return { prev };
    },
    onError: (e, _b, ctx) => {
      if (ctx?.prev) qc.setQueriesData({ queryKey: KEY }, ctx.prev);
      setErrors(e.fieldErrors);
      if (!Object.keys(e.fieldErrors).length) toast.error(e.message);
    },
    onSuccess: () => { toast.success(t('sample.created')); setCode(''); setName(''); setDescription(''); setErrors({}); },
    onSettled: () => qc.invalidateQueries({ queryKey: KEY }),
  });
  const err = (f: string) => errors[f]?.[0] ?? errors[f.charAt(0).toUpperCase() + f.slice(1)]?.[0];
  return (
    <form className="flex flex-col gap-3" noValidate onSubmit={(e) => { e.preventDefault(); create.mutate({ code, name, description: description || null }); }}>
      <Field label={t('sample.code')} required error={err('code')}>{(id, d) => <Input id={id} aria-describedby={d} value={code} invalid={!!err('code')} onChange={(e) => setCode(e.target.value)} className="mono" dir="ltr" />}</Field>
      <Field label={t('sample.name')} required error={err('name')}>{(id, d) => <Input id={id} aria-describedby={d} value={name} invalid={!!err('name')} onChange={(e) => setName(e.target.value)} />}</Field>
      <Field label={t('sample.description')} optionalLabel={t('common.optional')} error={err('description')}>{(id, d) => <Textarea id={id} aria-describedby={d} value={description} onChange={(e) => setDescription(e.target.value)} />}</Field>
      <div><Button type="submit" variant="primary" icon={<Plus />} loading={create.isPending}>{t('common.create')}</Button></div>
    </form>
  );
}

function ItemsList() {
  const { t, i18n } = useTranslation();
  const q = useApiList<Item>(KEY, '/sample/items', 10);
  if (q.isPending) return <ScreenState kind="loading" />;
  if (q.isError) return <ScreenState kind="error" traceId={q.error.traceId} onRetry={() => void q.refetch()} description={q.error.code === 'feature_disabled' ? t('sample.flagOff') : undefined} />;
  const items = q.data.pages.flatMap((p) => p.items);
  if (!items.length) return <ScreenState kind="empty" title={t('sample.empty.t')} description={t('sample.empty.d')} />;
  const fmt = new Intl.DateTimeFormat(i18n.language === 'ar' ? 'ar-SA-u-nu-latn' : 'en-GB', { dateStyle: 'medium', timeStyle: 'short' });
  return (
    <>
      <div className="tbl-wrap">
        <table className="tbl" data-testid="items-table">
          <caption className="sr-only">{t('sample.items')}</caption>
          <thead><tr><th>{t('sample.code')}</th><th>{t('sample.name')}</th><th>{t('dk.sample.colUpdated')}</th></tr></thead>
          <tbody>
            {items.map((it) => (
              <tr key={it.id} style={{ opacity: it.pending ? 0.55 : 1 }}>
                <td><span className="id">{it.code}</span></td>
                <td className="strong">{it.name}</td>
                <td className="num">{fmt.format(new Date(it.createdAt))}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <div className="tbl-foot">
        <span>{t('common.showing', { count: items.length })}</span>
        {q.hasNextPage && <Button size="sm" onClick={() => void q.fetchNextPage()} loading={q.isFetchingNextPage}>{t('common.loadMore')}</Button>}
      </div>
    </>
  );
}

function FileScan() {
  const { t } = useTranslation();
  const inputRef = useRef<HTMLInputElement>(null);
  const [fileId, setFileId] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const status = useApiQuery<FileInfo>(['file', fileId], `/kernel/files/${fileId}`, {
    enabled: !!fileId,
    refetchInterval: (q) => (q.state.data && (q.state.data.status === 'clean' || q.state.data.status === 'rejected') ? false : 1000),
  });

  const upload = async (file: File) => {
    setBusy(true);
    try {
      const begin = await api.post<{ fileId: string; uploadUrl: string }>('/kernel/files', { ownerModule: 'sample', ownerRef: null, name: file.name, contentType: file.type || 'application/octet-stream', size: file.size });
      const put = await fetch(begin.uploadUrl, { method: 'PUT', body: file, headers: { ...headersFor(), 'Content-Type': file.type || 'application/octet-stream' } });
      if (!put.ok) throw new Error(`upload ${put.status}`);
      await request(`/kernel/files/${begin.fileId}/complete`, { method: 'POST' });
      setFileId(begin.fileId);
    } catch (e) {
      toast.error(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };

  const f = status.data;
  return (
    <Card>
      <CardHeader title={t('sample.files')} icon={<FileUp />} />
      <CardBody className="flex flex-col gap-3">
        <p className="muted text-[13px]">{t('sample.filesHint')}</p>
        <input ref={inputRef} type="file" className="sr-only" aria-label={t('sample.chooseFile')} data-testid="file-input" onChange={(e) => { const file = e.target.files?.[0]; if (file) void upload(file); e.target.value = ''; }} />
        <div className="flex flex-wrap gap-2">
          <Button icon={<FileUp />} loading={busy} onClick={() => inputRef.current?.click()}>{t('sample.chooseFile')}</Button>
          <Button variant="ghost" icon={<ShieldAlert />} disabled={busy} onClick={() => void upload(new File([EICAR], 'eicar.com.txt', { type: 'text/plain' }))}>{t('sample.uploadEicar')}</Button>
        </div>
        {f && (
          <div className="flex items-center gap-3 flex-wrap" data-testid="file-status" data-status={f.status}>
            <span className="font-medium truncate">{f.name}</span>
            <Chip tone={FILE_TONE[f.status]}>{t(`file.${f.status}`)}</Chip>
            {f.rejectReason && <span className="tag mono">{f.rejectReason}</span>}
            {f.status === 'clean' && f.downloadUrl && <a className="btn btn-secondary btn-sm" href={f.downloadUrl} download={f.name}><Download className="ic" aria-hidden />{t('common.download')}</a>}
          </div>
        )}
      </CardBody>
    </Card>
  );
}

function AuditCard() {
  const { t } = useTranslation();
  const { can } = useSession();
  const [result, setResult] = useState<Verify | null>(null);
  const allowed = can(perm('audit.verify'));
  const verify = useMutation<Verify, ApiError>({ mutationFn: () => api.get<Verify>('/kernel/audit/verify'), onSuccess: setResult, onError: (e) => toast.error(e.message) });
  useEffect(() => setResult(null), [allowed]);
  return (
    <Card>
      <CardHeader title={t('sample.audit')} icon={<ShieldCheck />} />
      <CardBody className="flex flex-col gap-3">
        {allowed ? <div><Button icon={<ShieldCheck />} loading={verify.isPending} onClick={() => verify.mutate()}>{t('sample.verify')}</Button></div> : <p className="muted text-[13px]">{t('sample.noAudit')}</p>}
        {result && (result.ok
          ? <Chip tone="green" data-testid="audit-result">{t('sample.chainOk', { count: result.checked })}</Chip>
          : <Chip tone="red" data-testid="audit-result">{t('sample.chainBroken', { seq: result.firstBrokenSeq })}</Chip>)}
      </CardBody>
    </Card>
  );
}

/** /dev/sample: hello-world for the Sample module, exercising every kernel seam from the browser. */
export function SamplePage() {
  const { t } = useTranslation();
  return (
    <Page title={t('sample.title')} subtitle={t('sample.sub')}>
      <div className="grid gap-4 lg:grid-cols-[1fr_360px]">
        <Card><CardHeader title={t('sample.items')} /><ItemsList /></Card>
        <div className="flex flex-col gap-4">
          <Card><CardHeader title={t('sample.new')} icon={<Plus />} /><CardBody><CreateForm /></CardBody></Card>
          <FileScan />
          <AuditCard />
        </div>
      </div>
    </Page>
  );
}
