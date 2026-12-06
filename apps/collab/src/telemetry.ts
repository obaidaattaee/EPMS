import { metrics, trace, SpanStatusCode, type Attributes } from '@opentelemetry/api';

/**
 * OpenTelemetry for the collaboration server. The SDK starts only when OTEL_EXPORTER_OTLP_ENDPOINT is set (Compose and Helm set it),
 * so tests and local runs without a collector stay quiet. Traces cover document load/store and the HTTP health check; metrics count
 * connections, rejected tokens and store latency.
 */
export async function startTelemetry(serviceName = 'epms-collab'): Promise<() => Promise<void>> {
  if (!process.env.OTEL_EXPORTER_OTLP_ENDPOINT) return async () => {};
  const [{ NodeSDK }, { OTLPTraceExporter }, { OTLPMetricExporter }, { PeriodicExportingMetricReader }, { HttpInstrumentation }, { resourceFromAttributes }] =
    await Promise.all([
      import('@opentelemetry/sdk-node'),
      import('@opentelemetry/exporter-trace-otlp-proto'),
      import('@opentelemetry/exporter-metrics-otlp-proto'),
      import('@opentelemetry/sdk-metrics'),
      import('@opentelemetry/instrumentation-http'),
      import('@opentelemetry/resources'),
    ]);
  const sdk = new NodeSDK({
    resource: resourceFromAttributes({ 'service.name': process.env.OTEL_SERVICE_NAME ?? serviceName }),
    traceExporter: new OTLPTraceExporter(),
    metricReaders: [new PeriodicExportingMetricReader({ exporter: new OTLPMetricExporter(), exportIntervalMillis: 15_000 })],
    instrumentations: [new HttpInstrumentation()],
  });
  sdk.start();
  return () => sdk.shutdown();
}

const tracer = trace.getTracer('epms-collab');
const meter = metrics.getMeter('epms-collab');
export const telemetry = {
  connections: meter.createUpDownCounter('epms.collab.connections', { description: 'Open co-authoring connections' }),
  authRejected: meter.createCounter('epms.collab.auth_rejected', { description: 'Connections refused for a bad or expired token' }),
  storeDuration: meter.createHistogram('epms.collab.store.duration', { unit: 'ms', description: 'Round trip of a document store to the API' }),
};

/** Runs `fn` in a span; errors mark the span and are rethrown. */
export async function traced<T>(name: string, attributes: Attributes, fn: () => Promise<T>): Promise<T> {
  return tracer.startActiveSpan(name, { attributes }, async (span) => {
    try {
      return await fn();
    } catch (e) {
      span.recordException(e as Error);
      span.setStatus({ code: SpanStatusCode.ERROR });
      throw e;
    } finally {
      span.end();
    }
  });
}
