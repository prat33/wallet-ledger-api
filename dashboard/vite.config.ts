/// <reference types="vitest/config" />
import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// The API serves the built dashboard from its wwwroot, so the app and the API share an origin
// in production (no CORS). In development, Vite proxies API and hub calls to the API.
const api = process.env.WALLET_API_URL ?? 'http://localhost:5197'

export default defineConfig({
  plugins: [react()],
  build: {
    outDir: '../src/Wallet.Api/wwwroot',
    emptyOutDir: true,
  },
  server: {
    proxy: {
      '/api': api,
      '/hubs': { target: api, ws: true },
    },
  },
  test: {
    environment: 'node',
  },
})
