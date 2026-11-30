import { useSyncExternalStore } from 'react';

export const themeChoices = ['light', 'dark', 'contrast', 'system'] as const;
export type ThemeChoice = (typeof themeChoices)[number];
export type Theme = Exclude<ThemeChoice, 'system'>;

// public/theme-init.js reads the same key before the app loads.
const STORAGE_KEY = 'wsa.theme.v1';
const systemQueries = ['(prefers-contrast: more)', '(prefers-color-scheme: dark)'] as const;

const listeners = new Set<() => void>();
/** Kept in memory too, so a choice still works for this visit when the browser refuses to store it. */
let unsaved: ThemeChoice | null = null;

function isChoice(value: unknown): value is ThemeChoice {
  return themeChoices.includes(value as ThemeChoice);
}

/** The person's saved choice on this device. Light is the default, so nothing changes until someone chooses. */
export function readThemeChoice(): ThemeChoice {
  if (unsaved) return unsaved;
  try {
    const stored = window.localStorage.getItem(STORAGE_KEY);
    return isChoice(stored) ? stored : 'light';
  } catch {
    return 'light';
  }
}

function matches(query: string): boolean {
  return typeof window.matchMedia === 'function' && window.matchMedia(query).matches;
}

export function resolveTheme(choice: ThemeChoice): Theme {
  if (choice !== 'system') return choice;
  const [moreContrast, dark] = systemQueries;
  if (matches(moreContrast)) return 'contrast';
  return matches(dark) ? 'dark' : 'light';
}

function apply() {
  document.documentElement.dataset.theme = resolveTheme(readThemeChoice());
  listeners.forEach((listener) => listener());
}

export function chooseTheme(choice: ThemeChoice) {
  try {
    window.localStorage.setItem(STORAGE_KEY, choice);
    unsaved = null;
  } catch {
    unsaved = choice;
  }
  apply();
}

/** Applies the saved theme and follows changes from the operating system and from other tabs. Returns a stop. */
export function startThemeSync(): () => void {
  const queries = typeof window.matchMedia === 'function' ? systemQueries.map((query) => window.matchMedia(query)) : [];
  queries.forEach((query) => query.addEventListener('change', apply));
  const onStorage = (event: StorageEvent) => {
    // A null key means the whole store was cleared.
    if (event.key === STORAGE_KEY || event.key === null) apply();
  };
  window.addEventListener('storage', onStorage);
  apply();
  return () => {
    queries.forEach((query) => query.removeEventListener('change', apply));
    window.removeEventListener('storage', onStorage);
  };
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

export function useThemeChoice(): ThemeChoice {
  return useSyncExternalStore(subscribe, readThemeChoice, () => 'light');
}

/** The theme on screen, for the few things (such as a canvas) that must redraw when it changes. */
export function useTheme(): Theme {
  return useSyncExternalStore(
    subscribe,
    () => resolveTheme(readThemeChoice()),
    () => 'light',
  );
}

const forcedColorsQuery = '(forced-colors: active)';

function subscribeForcedColors(listener: () => void) {
  if (typeof window.matchMedia !== 'function') return () => {};
  const query = window.matchMedia(forcedColorsQuery);
  query.addEventListener('change', listener);
  return () => query.removeEventListener('change', listener);
}

/** Whether a Windows contrast theme is on. It replaces the app's colours, whichever theme is chosen. */
export function useForcedColors(): boolean {
  return useSyncExternalStore(
    subscribeForcedColors,
    () => matches(forcedColorsQuery),
    () => false,
  );
}
