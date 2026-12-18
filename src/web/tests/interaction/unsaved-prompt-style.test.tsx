import { afterEach, expect, it } from 'vitest';
import { act, cleanup, render, screen } from '@testing-library/react';
import { UnsavedChangesPrompt } from '../../src/components/UnsavedChangesPrompt';
import { requestNavigation, stayHere, useUnsavedChangesGuard } from '../../src/navigationGuard';

function Editor() {
  useUnsavedChangesGuard(true);
  return <UnsavedChangesPrompt />;
}

afterEach(() => {
  stayHere();
  cleanup();
});

it('asks in the same voice as the other confirmations: a hint-sized message, and the data-losing choice marked', async () => {
  render(<Editor />);
  act(() => requestNavigation(() => undefined));
  const leave = await screen.findByRole('button', { name: 'Leave without saving' });
  expect(leave.className).toContain('danger-button');
  expect(screen.getByRole('button', { name: 'Stay and keep editing' }).className).toContain('secondary-button');
  expect(screen.getByText(/You have changes that are not saved/).className).toContain('ui-section-hint');
});
