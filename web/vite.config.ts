import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// Build the SPA straight into the .NET host's wwwroot so Kestrel/Photino serve it.
export default defineConfig({
  plugins: [react()],
  base: './',
  build: {
    outDir: '../src/Bind.Ingestion.Desktop/wwwroot',
    emptyOutDir: true,
  },
})
