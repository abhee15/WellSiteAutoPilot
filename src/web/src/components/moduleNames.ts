import { createContext, useContext } from 'react';
import { t } from '../localization';

/** Module id to display name, from the catalog the signed-in person may read. Empty when they may not. */
export const ModuleNames = createContext<ReadonlyMap<string, string>>(new Map());

/** The module's name wherever one is known; its identifier only when there is no name to show. */
export function useModuleName(): (moduleId?: string | null) => string {
  const names = useContext(ModuleNames);
  return (moduleId) => (moduleId ? (names.get(moduleId) ?? moduleId) : '—');
}

/**
 * A module version wherever it stands as a fact beside a name or on its own: "v1.2.0". One form on every screen, so a
 * version never reads "1.2.0" in one row and "v1.2.0" in the next. A sentence says "version 1.2.0" through its own message.
 */
export function moduleVersionLabel(version?: string | null): string {
  return version ? t('module.versionShort', { version }) : '—';
}
