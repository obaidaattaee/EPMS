import { createCollabServer } from './server';
import { startTelemetry } from './telemetry';

const env = (k: string, d?: string) => {
  const v = process.env[k] ?? d;
  if (v === undefined || v === '') throw new Error(`${k} is not set`);
  return v;
};

// Dev defaults match backend/src/Epms.Host/appsettings.Development.json; deployments set real values through the environment.
const dev = process.env.NODE_ENV !== 'production';
const stopTelemetry = await startTelemetry();
const server = createCollabServer({
  port: Number(env('PORT', '1234')),
  secret: env('EPMS_COLLAB_SECRET', dev ? 'ZGV2LWNvbGxhYi1zZWNyZXQtMzItYnl0ZXMtbG9uZy4=' : undefined),
  api: {
    baseUrl: env('EPMS_API_URL', 'http://127.0.0.1:8080'),
    hostTemplate: env('EPMS_TENANT_HOST', '{slug}.localhost:8080'),
    internalKey: env('EPMS_INTERNAL_KEY', dev ? 'dev-internal-key' : undefined),
  },
});
await server.listen();
console.log(JSON.stringify({ level: 'info', msg: 'collab.listening', port: server.address.port }));
for (const sig of ['SIGTERM', 'SIGINT'] as const) {
  process.once(sig, () => void server.destroy().finally(() => stopTelemetry().finally(() => process.exit(0))));
}
