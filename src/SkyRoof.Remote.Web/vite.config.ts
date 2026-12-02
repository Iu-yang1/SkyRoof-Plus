import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import { uiLocalization } from './ui-localize';
export default defineConfig({
  plugins: [uiLocalization(), react()],
  server: { proxy: {
    '/api': 'http://127.0.0.1:8076',
    '/hub': { target: 'http://127.0.0.1:8076', ws: true },
    '/sim': { target: 'http://127.0.0.1:8076', ws: true }
  } }
});
