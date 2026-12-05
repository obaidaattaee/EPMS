import { api, ApiError, headersFor, request } from '@epms/api-client';

/** The ETag the API issues for a row version (`"v{n}"`), so a save can send If-Match without re-reading the row. */
export const etag = (version: number) => `"v${version}"`;

const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));

interface FileInfo { status: 'pending' | 'quarantined' | 'clean' | 'rejected'; rejectReason: string | null }

/** Uploads through the kernel file service and waits for the malware scan. Resolves to the file id, or throws `{ rejected }`. */
export async function uploadScanned(file: File, ownerModule: string): Promise<string> {
  const type = file.type || 'application/octet-stream';
  const begin = await api.post<{ fileId: string; uploadUrl: string }>('/kernel/files', { ownerModule, ownerRef: null, name: file.name, contentType: type, size: file.size });
  const put = await fetch(begin.uploadUrl, { method: 'PUT', body: file, headers: { ...headersFor(), 'Content-Type': type } });
  if (!put.ok) throw new Error(`upload ${put.status}`);
  await request(`/kernel/files/${begin.fileId}/complete`, { method: 'POST' });
  let f: FileInfo | undefined;
  for (let i = 0; i < 60; i++) {
    f = await api.get<FileInfo>(`/kernel/files/${begin.fileId}`);
    if (f.status === 'clean' || f.status === 'rejected') break;
    await sleep(1000);
  }
  if (f?.status !== 'clean') throw new FileRejectedError(f?.rejectReason ?? f?.status ?? 'timeout');
  return begin.fileId;
}

export class FileRejectedError extends Error {
  constructor(readonly reason: string) { super(reason); this.name = 'FileRejectedError'; }
}

/** Saves a server-generated file (template, error report) under a local name. */
export async function download(path: string, name: string) {
  const res = await request<Blob>(path, { raw: true });
  const url = URL.createObjectURL(res.data);
  const a = document.createElement('a');
  a.href = url;
  a.download = name;
  a.click();
  URL.revokeObjectURL(url);
}

/** Field errors of a 422 keyed by camelCase property (`steps[0]` stays as is), or null when the error is not a validation problem. */
export function fieldErrorsOf(err: unknown): Record<string, string> | null {
  if (!(err instanceof ApiError)) return null;
  const entries = Object.entries(err.fieldErrors);
  if (!entries.length) return null;
  return Object.fromEntries(entries.map(([k, v]) => [k.charAt(0).toLowerCase() + k.slice(1), v[0] ?? '']));
}

/** True when the server refused a stale save (412) — the screen reloads the latest version. */
export const isStale = (err: unknown) => err instanceof ApiError && err.status === 412;
