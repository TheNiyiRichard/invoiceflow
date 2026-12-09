import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
import { netlifyHeaders, securityHeaders } from './security-headers.js'

// https://vite.dev/config/
export default defineConfig({
  plugins: [react(), netlifyHeaders()],
  server: {
    port: 5173,
    strictPort: true,
    proxy: {
      '/api': {
        target: 'https://localhost:7171', // your API's https port
        changeOrigin: true,
        secure: false, // trusts the local dev certificate only, never in production
      },
    },
  },
  // `npm run preview`: the built app with its real security headers (the /api proxy carries over from server)
  preview: {
    port: 4173,
    strictPort: true,
    headers: securityHeaders,
  },
})