import { useEffect, useState } from 'react';
import type { ReactNode, Ref } from 'react';
import './tabStrip.css';

/** One appearance for page navigation and in-place tabpanels; semantics belong to their wrappers. */
export function TabStrip({
  label,
  mode,
  children,
}: {
  label: string;
  mode: 'navigation' | 'tabs';
  children: ReactNode;
}) {
  const strip = useMoreTabsCue();
  return mode === 'navigation' ? (
    <nav className="tab-strip" ref={strip} aria-label={label}>
      {children}
    </nav>
  ) : (
    <div className="tab-strip" ref={strip} role="tablist" aria-label={label}>
      {children}
    </div>
  );
}

/** Marks the edges where more tabs are scrolled out of sight, so the style sheet can fade them. */
function useMoreTabsCue() {
  const [strip, setStrip] = useState<HTMLElement | null>(null);
  useEffect(() => {
    if (!strip) return undefined;
    const update = () => {
      // A pixel of tolerance: zoom leaves fractions that are not hidden content.
      const scrolled = Math.abs(strip.scrollLeft);
      strip.toggleAttribute('data-more-start', scrolled > 1);
      strip.toggleAttribute('data-more-end', scrolled + strip.clientWidth < strip.scrollWidth - 1);
    };
    update();
    strip.addEventListener('scroll', update, { passive: true });
    const resize = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(update);
    resize?.observe(strip);
    // Counts and tabs that arrive later change the width of the content, not of the strip.
    const content = new MutationObserver(update);
    content.observe(strip, { childList: true, characterData: true, subtree: true });
    return () => {
      strip.removeEventListener('scroll', update);
      resize?.disconnect();
      content.disconnect();
    };
  }, [strip]);
  return setStrip;
}

export function TabBar({
  children,
  action,
  rootRef,
  compactOnNarrow,
}: {
  children: ReactNode;
  action?: ReactNode;
  rootRef?: Ref<HTMLDivElement>;
  compactOnNarrow?: boolean;
}) {
  return (
    <div className="tab-bar" ref={rootRef} data-compact-on-narrow={compactOnNarrow || undefined}>
      {children}
      {action && <div className="tab-bar-action">{action}</div>}
    </div>
  );
}
