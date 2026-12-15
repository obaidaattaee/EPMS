import { defineConfig } from 'vitest/config';
import react from '@vitejs/plugin-react';
import tailwindcss from '@tailwindcss/vite';

// Operator console: separate app and origin from tenant apps (doc 12, SDC-01). The proxy keeps the host; operator routes are tenantless.
const api = process.env.EPMS_API ?? 'http://127.0.0.1:8080';
export default defineConfig({
  plugins: [react(), tailwindcss()],
  server: {
    port: 5174,
    strictPort: true,
    host: true,
    allowedHosts: ['.localhost'],
    watch: process.env.EPMS_WATCH_POLL === 'true' ? { usePolling: true, interval: 300 } : undefined,
    proxy: {
      '/api': { target: api, changeOrigin: false },
      '/operator-bff': { target: api, changeOrigin: false },
    },
  },
  build: { sourcemap: true, chunkSizeWarningLimit: 1500 },
  test: { environment: 'jsdom', globals: true, setupFiles: ['./vitest.setup.ts'], css: false, include: ['src/**/*.test.{ts,tsx}'] },
});
