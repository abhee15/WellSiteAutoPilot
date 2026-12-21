import { useEffect, useState } from 'react';

/**
 * The authoring workbench's widths, in the `em` of its content box, where its layout changes. The same numbers are in
 * the container queries in `authoringFlow.css` and in `tools/design-preview/capture-authoring.py`, which checks them in
 * a real browser.
 *
 * From `sidePanelEm` (every laptop with the menu open, about 1200 px wide and up) the tests, and in the Flow tab the
 * chosen step too, sit in a panel on the right that stays in view; below it everything stacks. From `outlineColumnEm`
 * (a large screen) the Workflow outline becomes a column on the left; below it, it is a row above the work area so the
 * editor keeps its width.
 */
export const sidePanelEm = 56;
export const outlineColumnEm = 80;

/**
 * How wide an element's content box is in its own `em`, or null until it is measured (and where it cannot be). It takes
 * the element itself, as a callback ref sets it in state, so measuring starts whenever the element appears.
 */
export function useWidthInEm(target: HTMLElement | null): number | null {
  const [width, setWidth] = useState<number | null>(null);
  useEffect(() => {
    if (!target || typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(([entry]) => {
      const fontSize = parseFloat(getComputedStyle(target).fontSize) || 16;
      setWidth(entry.contentRect.width / fontSize);
    });
    observer.observe(target);
    return () => observer.disconnect();
  }, [target]);
  return width;
}

/** The nearest ancestor that scrolls up and down, or null when the window does. */
function scrollParent(element: HTMLElement): HTMLElement | null {
  for (let parent = element.parentElement; parent; parent = parent.parentElement) {
    const { overflowY } = getComputedStyle(parent);
    if (overflowY === 'auto' || overflowY === 'scroll') return parent;
  }
  return null;
}

/**
 * Keeps a sticky side panel usable when it is taller than the area it scrolls in. A short panel sticks to the top as its
 * stylesheet says. A tall one would stick with its end out of sight, so it is given a top that lets it scroll with the
 * page until its end is in view and only then stick: every part of it can be reached without a scroller of its own,
 * which the UI conventions forbid inside the page's. The top is written to `--authoring-panel-top` in pixels, a measured
 * value like `--pane-top`; removing it puts back the stylesheet's own top.
 */
export function useStickyPanelTop(element: HTMLElement | null): void {
  useEffect(() => {
    if (!element || typeof ResizeObserver === 'undefined') return;
    const scroller = scrollParent(element);
    const place = () => {
      const room = scroller ? scroller.clientHeight : window.innerHeight;
      // The panel keeps a gap of one rem (--space-16) from the bottom, as it does from the top.
      const gap = parseFloat(getComputedStyle(document.documentElement).fontSize) || 16;
      const height = element.getBoundingClientRect().height;
      if (height + gap * 2 > room) element.style.setProperty('--authoring-panel-top', `${room - height - gap}px`);
      else element.style.removeProperty('--authoring-panel-top');
    };
    const observer = new ResizeObserver(place);
    observer.observe(element);
    if (scroller) observer.observe(scroller);
    window.addEventListener('resize', place);
    return () => {
      observer.disconnect();
      window.removeEventListener('resize', place);
    };
  }, [element]);
}
