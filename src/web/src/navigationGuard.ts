import { useCallback, useEffect, useId, useSyncExternalStore } from 'react';

/**
 * Warns before in-app navigation or a reload throws away edits.
 *
 * A form calls `useUnsavedChangesGuard(unsaved)` where `unsaved` means "differs from what was loaded or last saved",
 * not "the person touched a field", so reverting an edit makes the form clean again. While any form is unsaved:
 *  - reload and close show the browser's own prompt (its text cannot be customised);
 *  - a sidebar link, Back/Forward or an edited address is caught at `hashchange` and undone in the history list
 *    (a new entry is stepped back off, a Back or Forward is moved back the same distance), so the list stays as it
 *    was and the next Back still goes one page back; <UnsavedChangesPrompt /> then asks Stay or Leave;
 *  - in-page selection changes (`useHashDetail`) ask through `requestNavigation`.
 * Nothing is saved as a draft: that would raise stale-revision questions the API contract does not answer.
 */
const unsaved = new Set<string>();
const listeners = new Set<() => void>();
let pending: (() => void) | null = null;
/** The address a confirmed Leave is about to set; its hashchange passes through once. */
let allowedHash: string | null = null;

/**
 * Every history entry this page makes carries its position, so a Back or Forward that is being asked about can be
 * undone by moving the same number of entries the other way. Putting the old address on the new entry instead would
 * leave two entries with the same address, and the next Back would seem to do nothing.
 */
const indexKey = 'wsaHistoryIndex';
let currentIndex = 0;
/**
 * The entry an undo of the guard's own is heading to. Its hashchange passes silently, and Stay or Leave is asked only
 * once it lands, so the question never shows while the address still names the page being left.
 */
let restoring: { index: number; ask: () => void } | null = null;

const emit = () => listeners.forEach((listener) => listener());

function indexOfEntry(state: unknown): number | undefined {
  const value = state && typeof state === 'object' ? (state as Record<string, unknown>)[indexKey] : undefined;
  return typeof value === 'number' ? value : undefined;
}

function stampEntry(index: number) {
  const state: unknown = window.history.state;
  const base = state && typeof state === 'object' ? state : {};
  window.history.replaceState({ ...base, [indexKey]: index }, '');
  currentIndex = index;
}

function onBeforeUnload(event: BeforeUnloadEvent) {
  event.preventDefault();
  event.returnValue = '';
}

function onHashChange(event: HashChangeEvent) {
  const target = window.location.hash;
  // An entry without a position is new (a link, a typed address or code setting the hash), one after the last.
  const known = indexOfEntry(window.history.state);
  const index = known ?? currentIndex + 1;
  if (restoring !== null) {
    const undo = restoring;
    restoring = null;
    if (known === undo.index) {
      // The guard's own undo landed: the person is back where they were, so ask now.
      event.stopImmediatePropagation();
      currentIndex = index;
      undo.ask();
      return;
    }
  }
  const commit = () => {
    if (known === undefined) stampEntry(index);
    else currentIndex = index;
  };
  if (allowedHash === target) {
    allowedHash = null;
    commit();
    return;
  }
  if (unsaved.size === 0) {
    commit();
    return;
  }
  // Registered in the capture phase, so the router's own listeners never see a change that is being asked about.
  event.stopImmediatePropagation();
  const attempted = target;
  if (known === undefined) {
    // A new entry: step back off it. Leave makes it again; Stay leaves it as a forward entry nobody sees.
    restoring = {
      index: currentIndex,
      ask: () =>
        requestNavigation(() => {
          allowedHash = attempted;
          window.location.hash = attempted;
        }),
    };
    window.history.back();
  } else {
    // Back, Forward or a jump in the history list: move the same distance the other way, and again on Leave.
    const distance = known - currentIndex;
    restoring = {
      index: currentIndex,
      ask: () =>
        requestNavigation(() => {
          allowedHash = attempted;
          window.history.go(distance);
        }),
    };
    window.history.go(-distance);
  }
}

/** Starts watching address changes; the guard only acts on them while a form has unsaved edits. */
function install() {
  const known = indexOfEntry(window.history.state);
  if (known === undefined) stampEntry(currentIndex);
  else currentIndex = known;
  window.addEventListener('hashchange', onHashChange, true);
}
if (typeof window !== 'undefined') install();

function attach() {
  // An entry can be replaced without a hashchange (a first save puts the new draft's address in place); if that
  // dropped its position, give it one again.
  if (indexOfEntry(window.history.state) === undefined) stampEntry(currentIndex);
  window.addEventListener('beforeunload', onBeforeUnload);
}
function detach() {
  window.removeEventListener('beforeunload', onBeforeUnload);
}

/** For a navigation the person already confirmed: lets that one address change through while edits still exist. */
export function allowHash(hash: string) {
  if (unsaved.size > 0) allowedHash = hash;
}

export function hasUnsavedChanges(): boolean {
  return unsaved.size > 0;
}

/** Runs `proceed` now when nothing is unsaved; otherwise holds it until the person chooses Leave. */
export function requestNavigation(proceed: () => void) {
  if (unsaved.size === 0) {
    proceed();
    return;
  }
  pending = proceed;
  emit();
}
export function confirmLeave() {
  const proceed = pending;
  pending = null;
  emit();
  proceed?.();
}
export function stayHere() {
  pending = null;
  emit();
}

/**
 * Returns `markSaved`, to call the moment a save succeeds and before the page navigates on: the form is clean from
 * then on, even though React has not re-rendered yet.
 */
export function useUnsavedChangesGuard(hasUnsaved: boolean): () => void {
  const token = useId();
  const release = useCallback(() => {
    if (!unsaved.delete(token)) return;
    if (unsaved.size === 0) {
      detach();
      if (pending) {
        pending = null;
        emit();
      }
    }
  }, [token]);
  useEffect(() => {
    if (!hasUnsaved) return;
    const wasEmpty = unsaved.size === 0;
    unsaved.add(token);
    if (wasEmpty) attach();
    return release;
  }, [hasUnsaved, token, release]);
  return release;
}

export function useNavigationQuestion(): boolean {
  return useSyncExternalStore(
    (listener) => {
      listeners.add(listener);
      return () => {
        listeners.delete(listener);
      };
    },
    () => pending !== null,
    () => false,
  );
}
