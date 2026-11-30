import { useCallback, useEffect, useRef, useState } from 'react';

/**
 * Phone navigation: the side panel is a drawer opened from the bar at the top. While it is open the page behind it is
 * inert; Escape, the close button and the backdrop close it and return focus to the Menu button; following a link
 * closes it and moves focus to the new page.
 */
export function useNavigationDrawer(narrow: boolean, focusPage: () => void) {
  const [requested, setRequested] = useState(false);
  const open = narrow && requested;
  const buttonRef = useRef<HTMLButtonElement>(null);
  const panelRef = useRef<HTMLElement>(null);
  const restore = useRef(false);

  // Widening the window must not leave a drawer waiting to reappear.
  if (!narrow && requested) setRequested(false);

  const shut = useCallback(() => {
    panelRef.current?.querySelector('details[open]')?.removeAttribute('open');
    setRequested(false);
  }, []);

  const close = useCallback(() => {
    restore.current = true;
    shut();
  }, [shut]);

  useEffect(() => {
    if (open) {
      panelRef.current?.querySelector<HTMLElement>('.nav-drawer-close')?.focus();
    } else if (restore.current) {
      restore.current = false;
      buttonRef.current?.focus();
    }
  }, [open]);

  useEffect(() => {
    if (!open) return undefined;
    const escape = (event: KeyboardEvent) => {
      // An open account menu inside the drawer takes the first Escape.
      if (event.key === 'Escape' && !panelRef.current?.querySelector('details[open]')) close();
    };
    document.addEventListener('keydown', escape, true);
    return () => document.removeEventListener('keydown', escape, true);
  }, [open, close]);

  const followLink = useCallback(
    (target: EventTarget) => {
      if (!open || !(target instanceof Element) || !target.closest('a[href]')) return;
      shut();
      // Once the page is no longer inert. A question the new address raised (unsaved changes) keeps the focus it took.
      window.requestAnimationFrame(() => {
        const active = document.activeElement;
        if (!active || active === document.body || panelRef.current?.contains(active)) focusPage();
      });
    },
    [open, shut, focusPage],
  );

  const show = useCallback(() => setRequested(true), []);

  return { open, buttonRef, panelRef, show, close, followLink };
}
