/**
 * Front-end error reporting. M00 logs to the console with the server trace id; the OTLP web exporter
 * (same collector as the backend) is wired with the observability work in M23.
 */
const seen = new WeakSet<object>();
export function reportError(error: unknown, traceId?: string) {
  if (typeof error === 'object' && error !== null) {
    if (seen.has(error)) return;
    seen.add(error);
  }
  console.error('[epms] route error', { traceId, error });
}
