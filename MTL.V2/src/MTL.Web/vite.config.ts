import { screenPalette } from './screenPalette.ts'
import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

const builtAt = new Date().toISOString()

export default defineConfig({
  plugins: [react(), {
    name: 'mtl-pwa-release',
    generateBundle() {
      this.emitFile({ type: 'asset', fileName: 'pwa-release', source: JSON.stringify({ builtAt }) })
    },
  }],
  build: {
    rollupOptions: {
      input: ['index.html', 'mobile/index.html'],
      output: {
        // Tesseract resolves <language>.traineddata.gz relative to langPath.
        assetFileNames: asset => asset.names.includes('vie.traineddata.gz')
          ? 'assets/ocr-[hash]/vie.traineddata.gz' : 'assets/[name]-[hash][extname]',
      },
    },
  },
  css: { postcss: { plugins: [screenPalette] } },
  define: {
    __WEB_BUILD_UTC__: JSON.stringify(builtAt),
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
