import { Server } from '@hocuspocus/server';
import { TiptapTransformer } from '@hocuspocus/transformer';
import { epmsExtensions } from '@epms/editor';
import * as Y from 'yjs';
import { ApiError, InternalApi, type ApiConfig } from './api';
import { telemetry, traced } from './telemetry';
import { verifyToken, type CollabClaims } from './token';

/** The Y.Doc field the web editor's Collaboration extension binds to. */
export const FIELD = 'default';

export interface CollabConfig {
  port: number;
  secret: string;
  api: ApiConfig;
  debounceMs?: number;
  maxDebounceMs?: number;
  log?: (level: 'info' | 'warn' | 'error', msg: string, data?: Record<string, unknown>) => void;
}

interface Ctx {
  claims: CollabClaims;
}

/** The schema without browser-only plugins: the server only converts between Yjs and ProseMirror JSON. */
const extensions = epmsExtensions({ collaboration: true, interactive: false });
const transformer = TiptapTransformer.extensions(extensions);

export function contentToState(content: unknown): Uint8Array {
  return Y.encodeStateAsUpdate(transformer.toYdoc(content, FIELD));
}

export function stateToContent(doc: Y.Doc): unknown {
  return transformer.fromYdoc(doc, FIELD);
}

/**
 * Co-authoring server (AUT-04, M04 §5.4). Clients present a short-lived HMAC token from the API; documents load from and store to
 * the API's internal hook, which re-projects clauses, records editors and publishes Aut.ContentSaved. Only the API decides who may
 * edit; this server just checks the signature, expiry and document name.
 */
export function createCollabServer(cfg: CollabConfig): Server<Ctx> {
  const api = new InternalApi(cfg.api);
  const log = cfg.log ?? ((level, msg, data) => console[level === 'info' ? 'log' : level](JSON.stringify({ level, msg, ...data })));
  // Users whose changes reached each document since its last store (sent as "editors").
  const editors = new Map<string, Set<string>>();
  const parse = (name: string) => {
    const i = name.indexOf(':');
    return { tenant: name.slice(0, i), variant: name.slice(i + 1) };
  };

  const server: Server<Ctx> = new Server<Ctx>({
    port: cfg.port,
    quiet: true,
    debounce: cfg.debounceMs ?? 2000,
    maxDebounce: cfg.maxDebounceMs ?? 30000,
    websocketOptions: { maxPayload: 16 * 1024 * 1024 },

    async onRequest({ request, response }) {
      if (request.url === '/health') {
        response.writeHead(200, { 'Content-Type': 'text/plain' });
        response.end('ok');
        throw null; // handled: stop Hocuspocus from answering too
      }
    },

    async onAuthenticate({ token, documentName, connectionConfig }) {
      const claims = verifyToken(token, cfg.secret, documentName);
      if (!claims) {
        telemetry.authRejected.add(1);
        log('warn', 'collab.auth_rejected', { documentName });
        throw new Error('unauthorized');
      }
      connectionConfig.readOnly = false;
      return { claims } satisfies Ctx;
    },

    async onConnect() {
      telemetry.connections.add(1);
    },

    async onDisconnect() {
      telemetry.connections.add(-1);
    },

    onLoadDocument: ({ document, documentName }) => traced('collab.load', { 'epms.document': documentName }, async () => {
      const { tenant, variant } = parse(documentName);
      const loaded = await api.load(tenant, variant);
      const update = loaded.state ? new Uint8Array(Buffer.from(loaded.state, 'base64')) : contentToState(loaded.content);
      Y.applyUpdate(document, update);
      if (!loaded.state) {
        // Persist the state built from the JSON right away: every later load (and every browser's offline copy) must share this one
        // Yjs history, or two independently built histories would merge into duplicated content.
        await api.store(tenant, variant, { state: Buffer.from(update).toString('base64'), content: loaded.content, editors: [], initial: true });
      }
      log('info', 'collab.loaded', { documentName, fromState: Boolean(loaded.state) });
      return document;
    }),

    /** Ctrl/Cmd+S in the editor: store now instead of waiting for the debounce, then tell the client it's saved. Also relays comment pings. */
    async onStateless({ payload, document, documentName, connection }) {
      let msg: { type?: string } = {};
      try { msg = JSON.parse(payload) as { type?: string }; } catch { return; }
      // A comment thread changed: tell the other editors of this document to refresh their comments panel.
      if (msg.type === 'comments') { document.broadcastStateless(JSON.stringify({ type: 'comments' })); return; }
      if (msg.type !== 'save') return;
      const id = `onStoreDocument-${documentName}`;
      const { debouncer } = server.hocuspocus;
      if (debouncer.isDebounced(id)) await debouncer.executeNow(id);
      connection.sendStateless(JSON.stringify({ type: 'saved', at: new Date().toISOString(), clients: document.getConnectionsCount() }));
    },

    async onChange({ documentName, context }) {
      const user = (context as Ctx | undefined)?.claims?.user;
      if (!user) return;
      let set = editors.get(documentName);
      if (!set) editors.set(documentName, (set = new Set()));
      set.add(user);
    },

    onStoreDocument: ({ document, documentName }) => traced('collab.store', { 'epms.document': documentName }, async () => {
      const { tenant, variant } = parse(documentName);
      const who = [...(editors.get(documentName) ?? [])];
      const content = stateToContent(document);
      const state = Buffer.from(Y.encodeStateAsUpdate(document)).toString('base64');
      const started = performance.now();
      try {
        await api.store(tenant, variant, { state, content, editors: who });
        telemetry.storeDuration.record(performance.now() - started);
        editors.delete(documentName);
        log('info', 'collab.stored', { documentName, editors: who.length });
      } catch (e) {
        // A locked version (submitted meanwhile) or an invalid document is reported and not retried; anything else is retried
        // on the next change, since the editors set is kept.
        log(e instanceof ApiError && e.status < 500 ? 'warn' : 'error', 'collab.store_failed', { documentName, error: String(e) });
        if (e instanceof ApiError && e.status < 500) editors.delete(documentName);
        else throw e;
      }
    }),
  });
  return server;
}
