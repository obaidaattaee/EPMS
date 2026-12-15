import { defineConfig } from 'vitest/config';
import react from '@vitejs/plugin-react';
import tailwindcss from '@tailwindcss/vite';

// Tenants are subdomains (nour.localhost:5173). The proxy keeps the original Host so the API resolves the tenant.
export default defineConfig({
  plugins: [react(), tailwindcss()],
  server: {
    port: 5173,
    strictPort: true,
    host: true,
    allowedHosts: ['.localhost'],
    // compose.yaml runs this on a mounted folder: EPMS_WATCH_POLL=true when file changes aren't picked up (some Docker setups).
    watch: process.env.EPMS_WATCH_POLL === 'true' ? { usePolling: true, interval: 300 } : undefined,
    proxy: {
      '/api': { target: process.env.EPMS_API ?? 'http://127.0.0.1:8080', changeOrigin: false },
      '/bff': { target: process.env.EPMS_API ?? 'http://127.0.0.1:8080', changeOrigin: false },
      '/collab': { target: process.env.EPMS_COLLAB ?? 'ws://127.0.0.1:1234', ws: true },
    },
  },
  build: { sourcemap: true, chunkSizeWarningLimit: 1500 },
  test: { environment: 'jsdom', globals: true, setupFiles: ['./vitest.setup.ts'], css: false, include: ['src/**/*.test.{ts,tsx}'] },
});
