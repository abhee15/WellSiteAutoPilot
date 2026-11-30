import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react';
import { chooseTheme, readThemeChoice, resolveTheme, startThemeSync, themeChoices } from '../../src/theme';
import { UserMenu } from '../../src/components/UserMenu';

const initScript = readFileSync(resolve(__dirname, '../../public/theme-init.js'), 'utf8');
const root = () => document.documentElement.dataset.theme;

/** A matchMedia whose answers the test can change. */
function device(...active: string[]) {
  const on = new Set(active);
  const listeners = new Set<() => void>();
  vi.stubGlobal('matchMedia', (query: string) => ({
    get matches() {
      return on.has(query);
    },
    addEventListener: (_: string, listener: () => void) => listeners.add(listener),
    removeEventListener: (_: string, listener: () => void) => listeners.delete(listener),
  }));
  return {
    set(query: string, value: boolean) {
      if (value) on.add(query);
      else on.delete(query);
      listeners.forEach((listener) => listener());
    },
  };
}
const dark = '(prefers-color-scheme: dark)';
const more = '(prefers-contrast: more)';

beforeEach(() => window.localStorage.clear());
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  delete document.documentElement.dataset.theme;
});

it('stays light until a person chooses, whatever the device prefers', () => {
  device(dark, more);
  expect(readThemeChoice()).toBe('light');
  expect(resolveTheme(readThemeChoice())).toBe('light');
  window.localStorage.setItem('wsa.theme.v1', 'neon');
  expect(readThemeChoice()).toBe('light');
});

it('follows the device under System, with more contrast ahead of dark, and reacts to changes', () => {
  const system = device(dark);
  const stop = startThemeSync();
  chooseTheme('system');
  expect(root()).toBe('dark');
  system.set(more, true);
  expect(root()).toBe('contrast');
  system.set(more, false);
  system.set(dark, false);
  expect(root()).toBe('light');
  stop();
});

it('follows a choice made in another tab', () => {
  const stop = startThemeSync();
  window.localStorage.setItem('wsa.theme.v1', 'contrast');
  window.dispatchEvent(new StorageEvent('storage', { key: 'wsa.theme.v1' }));
  expect(root()).toBe('contrast');
  stop();
});

it('applies a choice for the visit when the browser will not store it', () => {
  const refused = vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
    throw new Error('blocked');
  });
  chooseTheme('dark');
  expect(root()).toBe('dark');
  expect(readThemeChoice()).toBe('dark');
  refused.mockRestore();
  chooseTheme('light');
});

it('sets the same theme before the app loads as the app does after', () => {
  for (const active of [[], [dark], [more], [dark, more]]) {
    for (const stored of [null, 'neon', ...themeChoices]) {
      device(...active);
      window.localStorage.clear();
      if (stored) window.localStorage.setItem('wsa.theme.v1', stored);
      delete document.documentElement.dataset.theme;
      new Function(initScript)();
      expect(root(), `${stored} with ${active.join(' ')}`).toBe(resolveTheme(readThemeChoice()));
    }
  }
});

it('offers the appearance choice in the account menu and applies it at once', () => {
  render(<UserMenu user={null} isLoading={false} />);
  const group = screen.getByRole('group', { name: 'Appearance', hidden: true });
  expect(group).toBeTruthy();
  expect((screen.getByRole('radio', { name: 'Light', hidden: true }) as HTMLInputElement).checked).toBe(true);
  act(() => {
    fireEvent.click(screen.getByRole('radio', { name: 'High contrast', hidden: true }));
  });
  expect(root()).toBe('contrast');
  expect(window.localStorage.getItem('wsa.theme.v1')).toBe('contrast');
  expect((screen.getByRole('radio', { name: 'High contrast', hidden: true }) as HTMLInputElement).checked).toBe(true);
});

it('says in the menu that a Windows contrast theme overrides the choice', () => {
  const system = device('(forced-colors: active)');
  render(<UserMenu user={null} isLoading={false} />);
  expect(screen.getByText(/A Windows contrast theme is on/)).toBeTruthy();
  act(() => system.set('(forced-colors: active)', false));
  expect(screen.getByText(/System follows the device setting/)).toBeTruthy();
});
