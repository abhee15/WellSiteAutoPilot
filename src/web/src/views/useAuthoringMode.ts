import { useState } from 'react';

export type AuthoringMode = 'workflow' | 'flow' | 'editor';

const modes: readonly AuthoringMode[] = ['workflow', 'flow', 'editor'];

const STORAGE_KEY = 'wsa.authoring.mode';

function readStored(): AuthoringMode {
  try {
    const stored = window.localStorage.getItem(STORAGE_KEY);
    return modes.find((mode) => mode === stored) ?? 'workflow';
  } catch {
    return 'workflow';
  }
}

/** Which way of editing a module is open. Workflow is the default; the choice is remembered in this browser. */
export function useAuthoringMode() {
  const [mode, setMode] = useState<AuthoringMode>(readStored);
  function choose(next: AuthoringMode) {
    setMode(next);
    try {
      window.localStorage.setItem(STORAGE_KEY, next);
    } catch {
      /* the choice just is not remembered */
    }
  }
  return [mode, choose] as const;
}
