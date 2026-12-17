import { defineConfig } from 'vitest/config';
import react from '@vitejs/plugin-react';

export default defineConfig({
  plugins: [react()],
  test: {
    environment: 'jsdom',
    include: ['tests/interaction/**/*.test.tsx'],
    setupFiles: ['tests/interaction/setup.ts'],
    testTimeout: 30000,
    restoreMocks: true,
    clearMocks: true,
    // Used by `npm run test:coverage`. The numbers are a ratchet on what the interaction suite alone covers (the node
    // tests in tests/*.test.mjs add more): raise them when coverage goes up, never lower them to get a change through.
    coverage: {
      provider: 'v8',
      include: ['src/**/*.{ts,tsx}'],
      exclude: ['src/api/generated/**'],
      reporter: ['text-summary', 'json-summary'],
      thresholds: { lines: 83, statements: 79, functions: 78, branches: 69 }
    }
  }
});
