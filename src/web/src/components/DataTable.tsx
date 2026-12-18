import type { ReactNode } from 'react';
import './dataTable.css';

/**
 * The one table. `list` is the full-width record table that sits in a panel (panel gutters, uppercase column heads,
 * row hover); `embedded` is a small fact table inside running content such as a disclosure. The scroll wrapper and the
 * accessible name belong here so no page repeats them or forgets one.
 */
export function DataTable({ label, variant = 'list', stack, className, children }: {
  /** The table's accessible name, announced before its first row. */
  label: string;
  variant?: 'list' | 'embedded';
  /**
   * Show each row as a card when the table's own width cannot hold its columns: `compact` below 34em (about five
   * short columns), `wide` below 48em. Give every cell after the first a `data-label` with its column heading.
   */
  stack?: 'compact' | 'wide';
  /** Page-owned layout hooks only (column hiding, row selection); never base table styling. */
  className?: string;
  children: ReactNode;
}) {
  const base = variant === 'embedded' ? 'data-table-embedded' : 'activity-table';
  const classes = [base, stack && `data-table-stack-${stack}`, className].filter(Boolean).join(' ');
  // An embedded table sits in running content and often holds only text, so on a narrow screen it scrolls sideways
  // with nothing inside that can take focus. Like CodeBlock, its scroll area is then focusable and named, or a
  // keyboard user could not reach the hidden columns.
  const scrollArea = variant === 'embedded' ? { role: 'region', 'aria-label': label, tabIndex: 0 } : {};
  return <div className={stack ? 'table-wrap table-wrap-stack' : 'table-wrap'} {...scrollArea}>
    <table className={classes} aria-label={label}>{children}</table>
  </div>;
}
