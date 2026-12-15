/// <reference types="vitest/config" />
import tailwindcss from '@tailwindcss/vite'
import react from '@vitejs/plugin-react'
import { fileURLToPath } from 'node:url'
import { defineConfig } from 'vite'
import { VitePWA } from 'vite-plugin-pwa'

const agentWwwroot = fileURLToPath(new URL('../agent/src/Connector.Agent/wwwroot', import.meta.url))

// https://vite.dev/config/
export default defineConfig({
  // Shown on the phone's System screen, so you can tell whether it picked up a new build.
  define: { __BUILD_TIME__: JSON.stringify(new Date().toISOString()) },
  plugins: [
    react(),
    tailwindcss(),
    VitePWA({
      registerType: 'autoUpdate',
      injectRegister: false, // registered from main.tsx, phone only
      manifest: {
        name: 'Connector',
        short_name: 'Connector',
        description: 'Control your laptop from your phone',
        start_url: '/',
        scope: '/',
        display: 'standalone',
        background_color: '#0f1115',
        theme_color: '#0f1115',
        icons: [
          { src: '/icon-192.png', sizes: '192x192', type: 'image/png' },
          { src: '/icon-512.png', sizes: '512x512', type: 'image/png' },
        ],
      },
      workbox: {
        // App shell only. Never cache or intercept the API (SPEC › UX Principles).
        navigateFallbackDenylist: [/^\/api\//],
        runtimeCaching: [],
        // A new version takes over immediately and old shells are deleted, so the phone never runs a stale UI.
        skipWaiting: true,
        clientsClaim: true,
        cleanupOutdatedCaches: true,
        // Shows schedule reminders where push isn't declarative (Android). See public/push-sw.js.
        importScripts: ['/push-sw.js'],
      },
    }),
  ],
  build: {
    outDir: agentWwwroot,
    emptyOutDir: true,
  },
  server: {
    proxy: {
      '/api': { target: 'http://127.0.0.1:47821', changeOrigin: false, ws: true },
    },
  },
  test: {
    environment: 'jsdom',
    setupFiles: ['./src/test/setup.ts'],
    css: false,
  },
})
