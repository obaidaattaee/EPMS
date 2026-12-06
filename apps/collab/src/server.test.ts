import { createServer, type IncomingMessage, type Server as HttpServer } from 'node:http';
import type { AddressInfo } from 'node:net';
import { HocuspocusProvider, HocuspocusProviderWebsocket } from '@hocuspocus/provider';
import { project, type JsonNode } from '@epms/editor';
import WebSocket from 'ws';
import * as Y from 'yjs';
import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import { createCollabServer, FIELD } from './server';
import { signToken, verifyToken, type CollabClaims } from './token';

const SECRET = Buffer.from('test-collab-secret-32-bytes-long!').toString('base64');
const KEY = 'test-internal-key';
const DOC = 'nour:7b3a9d2e-0000-4000-8000-000000000001';
const VARIANT = DOC.split(':')[1]!;

const content: JsonNode = {
  type: 'doc',
  content: [
    {
      type: 'section',
      attrs: { key: 'purpose', mandatory: true, stableKey: 's1' },
      content: [
        { type: 'heading', attrs: { level: 1 }, content: [{ type: 'text', text: 'Purpose' }] },
        { type: 'clause', attrs: { stableKey: 'c1' }, content: [{ type: 'text', text: 'Protect data.' }] },
      ],
    },
  ],
};

interface Stored { host: string; key: string; body: { state: string; content: JsonNode; editors: string[]; initial?: boolean } }
const stored: Stored[] = [];
const loads: { host: string; key: string; url: string }[] = [];
let state: string | null = null;
let api: HttpServer;
let collab: ReturnType<typeof createCollabServer>;
let wsUrl = '';

const claims = (user: string, over: Partial<CollabClaims> = {}): CollabClaims => ({
  doc: DOC, tenant: 'nour', variant: VARIANT, user, exp: Math.floor(Date.now() / 1000) + 600, ...over,
});

const read = (req: IncomingMessage) => new Promise<string>((r) => {
  let s = '';
  req.on('data', (c: Buffer) => (s += c.toString('utf8')));
  req.on('end', () => r(s));
});

beforeAll(async () => {
  api = createServer(async (req, res) => {
    const key = String(req.headers['x-internal-key'] ?? '');
    const host = String(req.headers.host ?? '');
    if (req.method === 'GET') {
      loads.push({ host, key, url: req.url ?? '' });
      res.writeHead(200, { 'Content-Type': 'application/json' });
      res.end(JSON.stringify({ state, content, editable: true }));
      return;
    }
    const body = JSON.parse(await read(req)) as Stored['body'];
    stored.push({ host, key, body });
    state = body.state;
    res.writeHead(200, { 'Content-Type': 'application/json' });
    res.end('true');
  });
  await new Promise<void>((r) => api.listen(0, '127.0.0.1', () => r()));
  const apiPort = (api.address() as AddressInfo).port;
  collab = createCollabServer({
    port: 0, secret: SECRET, debounceMs: 50, maxDebounceMs: 200, log: () => {},
    api: { baseUrl: `http://127.0.0.1:${apiPort}`, hostTemplate: '{slug}.localhost:8080', internalKey: KEY },
  });
  await collab.listen();
  wsUrl = `ws://127.0.0.1:${collab.address.port}`;
});

afterAll(async () => {
  await collab.destroy();
  await new Promise((r) => api.close(r));
});

function connect(token: string) {
  const doc = new Y.Doc();
  const socket = new HocuspocusProviderWebsocket({ url: wsUrl, WebSocketPolyfill: WebSocket, maxAttempts: 1 });
  let failed = false;
  const synced = new Promise<boolean>((resolve) => {
    const provider = new HocuspocusProvider({
      websocketProvider: socket, name: DOC, document: doc, token,
      onSynced: () => resolve(true),
      onAuthenticationFailed: () => { failed = true; resolve(false); },
    });
    provider.attach(); // an explicitly passed socket isn't attached automatically
    (doc as Y.Doc & { provider?: HocuspocusProvider }).provider = provider;
  });
  const close = () => {
    (doc as Y.Doc & { provider?: HocuspocusProvider }).provider?.destroy();
    socket.destroy();
  };
  return { doc, synced, close, failed: () => failed };
}

/** Types into the first clause of the first section the way y-prosemirror stores it: section > clause > text. */
function typeInFirstClause(doc: Y.Doc, at: number, text: string) {
  const section = doc.getXmlFragment(FIELD).get(0) as Y.XmlElement;
  const clause = section.toArray().find((n) => n instanceof Y.XmlElement && n.nodeName === 'clause') as Y.XmlElement;
  (clause.get(0) as Y.XmlText).insert(at, text);
}

const until = async (cond: () => boolean, ms = 5000) => {
  const end = Date.now() + ms;
  while (!cond()) {
    if (Date.now() > end) throw new Error('timed out');
    await new Promise((r) => setTimeout(r, 25));
  }
};

describe('tokens', () => {
  it('accepts the API format and rejects tampering, expiry and other documents', () => {
    const t = signToken(claims('u03'), SECRET);
    expect(verifyToken(t, SECRET, DOC)?.user).toBe('u03');
    expect(verifyToken(t, SECRET, 'nour:other')).toBeNull();
    expect(verifyToken(t, Buffer.from('another-secret').toString('base64'), DOC)).toBeNull();
    expect(verifyToken(signToken(claims('u03', { exp: 1 }), SECRET), SECRET, DOC)).toBeNull();
    const [body, sig] = t.split('.');
    const forged = Buffer.from(JSON.stringify(claims('u01')), 'utf8').toString('base64url');
    expect(verifyToken(`${forged}.${sig}`, SECRET, DOC)).toBeNull();
    expect(verifyToken(`${body}`, SECRET, DOC)).toBeNull();
    // other tenant with the same variant id
    expect(verifyToken(signToken(claims('u03', { tenant: 'other', doc: `other:${VARIANT}` }), SECRET), SECRET, DOC)).toBeNull();
  });
});

describe('collaboration server', () => {
  it('refuses a connection without a valid token', async () => {
    const c = connect('not-a-token');
    expect(await c.synced).toBe(false);
    expect(c.failed()).toBe(true);
    c.close();
  });

  it('loads from JSON, merges two editors and stores state, content and editors through the internal hook', async () => {
    const a = connect(signToken(claims('u03'), SECRET));
    const b = connect(signToken(claims('u19'), SECRET));
    expect(await a.synced).toBe(true);
    expect(await b.synced).toBe(true);
    expect(loads[0]).toMatchObject({ host: 'nour.localhost:8080', key: KEY, url: `/api/v1/internal/aut/variants/${VARIANT}/state` });
    expect(loads).toHaveLength(1); // one load per open document, however many clients
    expect(stored[0]?.body).toMatchObject({ initial: true, editors: [] }); // the first state built from JSON is kept at once

    typeInFirstClause(a.doc, 0, 'Always ');
    typeInFirstClause(b.doc, 'Protect data.'.length, ' Now.');
    await until(() => stored.some((s) => JSON.stringify(s.body.content).includes('Always') && JSON.stringify(s.body.content).includes('Now.')));
    await until(() => new Set(stored.flatMap((s) => s.body.editors)).size === 2);

    const last = stored.at(-1)!;
    expect(last.host).toBe('nour.localhost:8080');
    expect(last.key).toBe(KEY);
    const rows = project(last.body.content);
    expect(rows.find((r) => r.key === 'c1')?.text).toBe('Always Protect data. Now.');
    expect(rows.find((r) => r.key === 's1')).toMatchObject({ number: '1', text: 'Purpose' }); // attrs survive the round trip
    expect(new Set(stored.flatMap((s) => s.body.editors))).toEqual(new Set(['u03', 'u19']));
    expect(a.doc.getXmlFragment(FIELD).toString()).toBe(b.doc.getXmlFragment(FIELD).toString());
    a.close();
    b.close();
  });

  it('reopens from the stored Yjs state after every client left (crash or restart recovery)', async () => {
    await until(() => state !== null);
    const before = loads.length;
    await new Promise((r) => setTimeout(r, 300)); // let the document unload
    const c = connect(signToken(claims('u03'), SECRET));
    expect(await c.synced).toBe(true);
    expect(loads.length).toBe(before + 1);
    expect(c.doc.getXmlFragment(FIELD).toString()).toContain('Always Protect data. Now.');
    c.close();
  });

  it('stores at once on a save request and confirms it', async () => {
    const c = connect(signToken(claims('u03'), SECRET));
    expect(await c.synced).toBe(true);
    const provider = (c.doc as Y.Doc & { provider?: HocuspocusProvider }).provider!;
    const reply = new Promise<string>((r) => provider.on('stateless', ({ payload }: { payload: string }) => r(payload)));
    const before = stored.length;
    typeInFirstClause(c.doc, 0, 'Saved: ');
    await until(() => !provider.hasUnsyncedChanges);
    provider.sendStateless(JSON.stringify({ type: 'save' }));
    expect(JSON.parse(await reply)).toMatchObject({ type: 'saved' });
    expect(stored.length).toBeGreaterThan(before);
    expect(JSON.stringify(stored.at(-1)!.body.content)).toContain('Saved: ');
    c.close();
  });

  it('answers the health check', async () => {
    const res = await fetch(`http://127.0.0.1:${collab.address.port}/health`);
    expect(res.status).toBe(200);
    expect(await res.text()).toBe('ok');
  });
});
