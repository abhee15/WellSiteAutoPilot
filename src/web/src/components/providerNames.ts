import { createContext, useContext, useMemo } from 'react';

/** Adapter key, in lower case, to the name the adapter gives itself ("foresite" to "ForeSite"). */
export type ProviderNameMap = ReadonlyMap<string, string>;

/**
 * The installed adapters' own names, read once for the whole app from the Server's list. `settled` is false only while the
 * first read is still running, so a screen never shows a key for a moment before its name arrives.
 * Outside the app (a view rendered on its own) there is no list, so nothing is pending and only the screen's own list names.
 */
export const ProviderNames = createContext<{ names: ProviderNameMap; settled: boolean }>({
  names: new Map(),
  settled: true,
});

/** Anything that carries an adapter's key and its own name: a provider, an adapter or an adapter profile. */
export type NamedProvider = { adapterKey?: string | null; key?: string | null; displayName?: string | null };

/**
 * The adapter a key or a source names. A reading's source is written by its adapter as the adapter's key, alone or with the
 * feed it came from after a colon ("cygnet", "foresite:controller-scan"); both belong to the adapter before the colon.
 */
export function adapterKeyOf(keyOrSource: string): string {
  const text = keyOrSource.trim();
  const colon = text.indexOf(':');
  return (colon > 0 ? text.slice(0, colon) : text).toLowerCase();
}

/** The names in `providers`, by lower-case key, after `names`; a provider without a name adds nothing. */
export function withProviders(names: ProviderNameMap, providers: readonly NamedProvider[] = []): ProviderNameMap {
  const own = providers.flatMap((provider) => {
    const key = (provider.adapterKey ?? provider.key ?? '').trim().toLowerCase();
    const name = provider.displayName?.trim() ?? '';
    return key && name ? [[key, name] as const] : [];
  });
  return own.length === 0 ? names : new Map([...names, ...own]);
}

/**
 * A provider's name as its adapter gives it, for a key or a reading's source. '—' when there is none. The text as written only
 * when no installed adapter names it (an adapter since removed, say), because it is then the one thing that identifies it.
 */
export function providerLabel(names: ProviderNameMap, keyOrSource?: string | null): string {
  const text = keyOrSource?.trim() ?? '';
  if (!text) return '—';
  return names.get(adapterKeyOf(text)) ?? text;
}

/**
 * Names a provider wherever a screen holds only its key. Every screen goes through this instead of looking the name up
 * itself, so a new provider is named by its own descriptor everywhere without a change here. `providers` is a list the screen
 * already has (its own adapters or authoring providers), whose names count too. While the app's first read of the names is
 * still running the answer is '', so a key never shows before its name.
 */
export function useProviderName(providers?: readonly NamedProvider[]): (keyOrSource?: string | null) => string {
  const { names, settled } = useContext(ProviderNames);
  const known = useMemo(() => withProviders(names, providers), [names, providers]);
  return (keyOrSource) => {
    const text = keyOrSource?.trim() ?? '';
    if (text && !settled && !known.has(adapterKeyOf(text))) return '';
    return providerLabel(known, keyOrSource);
  };
}

const keyPattern = /^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$/;

/**
 * Reads the installed adapters' names from the Server. Null when they cannot be read this time, so the caller keeps the names
 * it already has. Anything that is not a list of keys with names is left out rather than shown.
 */
export async function loadProviderNames(
  signal: AbortSignal,
  fetcher: typeof fetch = fetch,
): Promise<ProviderNameMap | null> {
  try {
    const response = await fetcher('/api/v1/adapter-names', { signal, credentials: 'same-origin', cache: 'no-store' });
    if (!response.ok) return null;
    const body: unknown = await response.json();
    if (!Array.isArray(body)) return null;
    return new Map(
      body.flatMap((item: unknown) => {
        if (!item || typeof item !== 'object') return [];
        const { adapterKey, displayName } = item as Record<string, unknown>;
        return typeof adapterKey === 'string' &&
          keyPattern.test(adapterKey) &&
          typeof displayName === 'string' &&
          displayName.trim().length > 0 &&
          displayName.length <= 128
          ? [[adapterKey.toLowerCase(), displayName.trim()] as const]
          : [];
      }),
    );
  } catch (cause) {
    if (signal.aborted) throw cause;
    return null;
  }
}

/** True when both hold exactly the same names, so a refresh that found nothing new hands no screen a new list. */
export function sameProviderNames(left: ProviderNameMap, right: ProviderNameMap): boolean {
  return left.size === right.size && [...left].every(([key, name]) => right.get(key) === name);
}
