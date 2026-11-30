import { createContext, useContext } from 'react';

/** Module id to display name, from the catalog the signed-in person may read. Empty when they may not. */
export const ModuleNames = createContext<ReadonlyMap<string, string>>(new Map());

/** The module's name wherever one is known; its identifier only when there is no name to show. */
export function useModuleName(): (moduleId?: string | null) => string {
  const names = useContext(ModuleNames);
  return (moduleId) => (moduleId ? (names.get(moduleId) ?? moduleId) : '—');
}
