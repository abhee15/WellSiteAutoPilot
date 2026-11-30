import { defineConfig, loadEnv } from 'vite';
import react from '@vitejs/plugin-react';
import {
  buildDevelopmentProxy,
  requireConfiguredDevelopmentAuth
} from './dev-auth-proxy';

export default defineConfig(({ command, mode }) => {
  // Builds never read or embed local test identities. Only the Vite dev
  // server can proxy authenticated requests.
  const proxy =
    command === 'serve'
      ? buildDevelopmentProxy(loadEnv(mode, process.cwd(), 'WSA_DEV_'))
      : undefined;

  return {
    // One style sheet for the whole app: sections load their code on demand, and their styles must not arrive in
    // whatever order the person happens to visit them, because order settles ties between rules.
    // Fonts stay files: the Server's content security policy loads them only from its own origin, not from data URLs.
    build: {
      cssCodeSplit: false,
      assetsInlineLimit: (file: string) => (/\.woff2?$/.test(file) ? false : undefined),
    },
    plugins: [
      react(),
      {
        name: 'wellsite-dev-auth-preflight',
        configureServer(server) {
          // The existing Node UI tests use Vite in middleware/SSR mode,
          // without an HTTP API proxy. Do not require a test persona there.
          if (!server.config.server.middlewareMode) {
            requireConfiguredDevelopmentAuth(proxy);
          }
        }
      }
    ],
    server: {
      host: '127.0.0.1',
      strictPort: true,
      port: 5173,
      // Absent explicit opt-in, no Negotiate requests reach a proxy that
      // cannot preserve connection-bound authentication.
      proxy
    }
  };
});
