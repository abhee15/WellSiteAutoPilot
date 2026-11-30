import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { act, cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { App } from '../../src/App';

const userId = '55555555-5555-4555-8555-555555555555';
const response = (value: unknown) => new Response(JSON.stringify(value), { status: 200 });
let narrow = true;
const listeners = new Set<() => void>();

beforeEach(() => {
  narrow = true;
  window.location.hash = '#assets';
  vi.stubGlobal('matchMedia', (query: string) => ({
    get matches() {
      return query === '(width < 48em)' && narrow;
    },
    media: query,
    addEventListener: (_: string, listener: () => void) => listeners.add(listener),
    removeEventListener: (_: string, listener: () => void) => listeners.delete(listener),
  }));
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string) =>
      response(
        url === '/api/v1/security/me'
          ? {
              userId,
              identityName: 'FIELD\\nav',
              isActive: true,
              roles: [],
              permissions: ['assets.read', 'logic.read'],
              assetScopeIds: [],
            }
          : url.includes('system/health')
            ? {}
            : url.includes('capabilities')
              ? { canCreateRoot: false, canCreateUnderAuthorizedParents: false }
              : [],
      ),
    ),
  );
});

afterEach(() => {
  cleanup();
  listeners.clear();
  vi.unstubAllGlobals();
  window.location.hash = '';
  localStorage.clear();
});

const drawer = () => document.getElementById('app-navigation') as HTMLElement;
const menuButton = () => screen.getByRole('button', { name: 'Menu' });

async function openMenu() {
  render(<App />);
  await screen.findByRole('link', { name: 'Logic setup', hidden: true });
  await userEvent.click(menuButton());
}

it('keeps the phone navigation closed behind a labelled Menu button', async () => {
  render(<App />);
  await screen.findByRole('link', { name: 'Logic setup', hidden: true });
  expect(menuButton().getAttribute('aria-expanded')).toBe('false');
  expect(menuButton().getAttribute('aria-controls')).toBe('app-navigation');
  expect(drawer().hidden).toBe(true);
  expect(screen.queryByRole('button', { name: /side panel/ })).toBeNull();
});

it('opens a labelled drawer over an inert page and closes it with its button', async () => {
  await openMenu();
  expect(drawer().hidden).toBe(false);
  expect(menuButton().getAttribute('aria-expanded')).toBe('true');
  expect(screen.getByRole('main').hasAttribute('inert')).toBe(true);
  expect(within(drawer()).getByRole('group', { name: 'Configure' })).not.toBeNull();
  expect(document.querySelector('.app-shell')?.classList.contains('nav-collapsed')).toBe(false);
  const close = screen.getByRole('button', { name: 'Close menu' });
  expect(document.activeElement).toBe(close);
  await userEvent.click(close);
  expect(drawer().hidden).toBe(true);
  expect(screen.getByRole('main').hasAttribute('inert')).toBe(false);
  expect(document.activeElement).toBe(menuButton());
});

it('closes the account menu before the drawer on Escape', async () => {
  await openMenu();
  const account = drawer().querySelector('details') as HTMLDetailsElement;
  await userEvent.click(account.querySelector('summary') as HTMLElement);
  expect(account.open).toBe(true);
  await userEvent.keyboard('{Escape}');
  expect(account.open).toBe(false);
  expect(drawer().hidden).toBe(false);
  await userEvent.keyboard('{Escape}');
  expect(drawer().hidden).toBe(true);
  expect(document.activeElement).toBe(menuButton());
});

it('closes on the backdrop', async () => {
  await openMenu();
  await userEvent.click(document.querySelector('.nav-scrim') as HTMLElement);
  expect(drawer().hidden).toBe(true);
});

it('closes after following a destination and moves focus to the page', async () => {
  await openMenu();
  await userEvent.click(within(drawer()).getByRole('link', { name: 'Logic setup' }));
  expect(drawer().hidden).toBe(true);
  await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('main')));
  expect(window.location.hash).toBe('#logic');
});

it('shows the side panel, with no drawer, once the window widens', async () => {
  await openMenu();
  narrow = false;
  act(() => listeners.forEach((listener) => listener()));
  expect(drawer().hidden).toBe(false);
  expect(screen.queryByRole('button', { name: 'Menu' })).toBeNull();
  expect(document.querySelector('.nav-scrim')).toBeNull();
  expect(screen.getByRole('button', { name: 'Collapse side panel' })).not.toBeNull();
});
