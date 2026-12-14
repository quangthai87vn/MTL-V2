import { screenPalette } from './screenPalette.ts'
import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

export default defineConfig({
  plugins: [react()],
  build: {
    rollupOptions: { input: ['index.html', 'mobile/index.html'] },
  },
  css: { postcss: { plugins: [screenPalette] } },
  define: {
    __WEB_BUILD_UTC__: JSON.stringify(new Date().toISOString()),
  },
  server: {
    port: 5173,
    proxy: {
      '/api': {
        target: 'http://localhost:5080',
        changeOrigin: true,
      },
    },
  },
})

