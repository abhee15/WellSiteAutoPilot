import { Suspense } from 'react';
import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, render, screen } from '@testing-library/react';
import { ErrorBoundary } from '../../src/components/ErrorBoundary';
import { lazySection } from '../../src/components/lazySection';

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
});

it('shows a section once its code arrives', async () => {
  const Section = lazySection(async () => () => <p>Section ready</p>);
  render(
    <Suspense fallback={<p>Opening</p>}>
      <Section />
    </Suspense>,
  );
  expect(await screen.findByText('Section ready')).toBeTruthy();
});

it('offers a reload, not a retry that cannot work, when a section cannot be fetched', async () => {
  vi.spyOn(console, 'error').mockImplementation(() => {});
  const Section = lazySection(() => Promise.reject(new TypeError('Failed to fetch dynamically imported module')));
  render(
    <ErrorBoundary scope="page">
      <Suspense fallback={<p>Opening</p>}>
        <Section />
      </Suspense>
    </ErrorBoundary>,
  );
  expect(await screen.findByRole('button', { name: 'Reload page' })).toBeTruthy();
  expect(screen.getByText(/could not be fetched from the server/)).toBeTruthy();
  expect(screen.queryByRole('button', { name: 'Try again' })).toBeNull();
});
