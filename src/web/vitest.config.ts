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
    // Measured in CI with `--coverage` and compared with tools/ci/coverage-policy/baseline.json.
    coverage: {
      provider: 'v8',
      include: ['src/**/*.{ts,tsx}'],
      exclude: ['src/api/generated/**', 'src/**/*.d.ts', 'src/main.tsx'],
      reporter: ['text-summary', 'json-summary'],
      reportsDirectory: '../../artifacts/coverage/web'
    }
  }
});
