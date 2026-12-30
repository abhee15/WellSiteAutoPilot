import { useEffect, useId, useLayoutEffect, useRef, useState } from 'react';
import type { ComponentProps, FormEvent, ReactNode } from 'react';
import { SlidersHorizontal, X } from 'lucide-react';
import { ActionButton } from './ActionButton';
import { SearchInput } from './SearchInput';
import { t } from '../localization';
import './filterToolbar.css';

export type FilterChip = { id: string; label: string; onRemove: () => void };

type FilterToolbarProps = {
  /** Accessible name of the whole toolbar. */
  label: string;
  /** The one search box. Everything else lives behind the Filters button. */
  search?: {
    value: string; onChange: (value: string) => void; placeholder?: string; label: string; maxLength?: number;
    /** Runs on Enter in the box, for a toolbar that can't be a form because it sits inside another form. */
    onEnter?: () => void;
  };
  /** Fields inside the Filters panel (selects, multi-selects, saved views). Omit for a search-only toolbar. */
  children?: ReactNode;
  /** One chip per applied filter shown in the panel; the count on the Filters button follows. */
  chips?: readonly FilterChip[];
  /** Whether anything (search included) narrows the list. Shows "Clear filters". */
  isFiltered?: boolean;
  onClear?: () => void;
  /** Quiet line beside the chips, such as "3 of 12 roles". */
  note?: ReactNode;
  /** Sits at the end of the first row (a Reload icon button, say). */
  trailing?: ReactNode;
  /** Makes the toolbar a form, so Enter applies the typed filters. Inside another form, use `search.onEnter` instead. */
  onSubmit?: () => void;
  className?: string;
  /** Pin the collapsed toolbar in its parent scroll pane on desktop; expanded filters stay in normal flow. */
  sticky?: boolean;
};

/**
 * The one way every list is searched and filtered: a search box and a Filters button on a single row, the filter
 * fields in a panel that opens in place, and a chip for each applied filter so nothing is hidden. On narrow screens
 * the search takes the full row and the Filters panel stacks its fields.
 */
export function FilterToolbar({ label, search, children, chips = [], isFiltered = false, onClear, note, trailing, onSubmit,
  className = '', sticky = false }: FilterToolbarProps) {
  const [open, setOpen] = useState(false);
  const panelId = useId();
  const root = useRef<HTMLElement | null>(null);
  useLayoutEffect(() => {
    if (!sticky || !open) return;
    // Only the toolbar's own pane moves. Tall filter and saved-view forms stay reachable in normal flow,
    // without adding another scroll region or moving the selected Asset details.
    const pane = root.current?.parentElement;
    if (pane && pane.scrollHeight > pane.clientHeight) pane.scrollTop = 0;
  }, [sticky, open]);

  useEffect(() => {
    if (!open) return;
    const onKey = (event: KeyboardEvent) => {
      if (event.key === 'Escape' && root.current?.contains(document.activeElement)) {
        setOpen(false);
        root.current.querySelector<HTMLButtonElement>('.filter-toolbar-toggle')?.focus({ preventScroll: true });
      }
    };
    document.addEventListener('keydown', onKey);
    return () => document.removeEventListener('keydown', onKey);
  }, [open]);

  const body = <>
    <div className="filter-toolbar-row">
      {search && <div className="filter-toolbar-search">
        <SearchInput maxLength={search.maxLength ?? 120} value={search.value} aria-label={search.label}
          placeholder={search.placeholder ?? search.label} onChange={event => search.onChange(event.target.value)}
          onKeyDown={search.onEnter && (event => { if (event.key === 'Enter') { event.preventDefault(); search.onEnter?.(); } })} />
      </div>}
      {children && <button type="button" className="filter-toolbar-toggle" aria-expanded={open} aria-controls={panelId}
        title={t('filters.toggle')} onClick={() => setOpen(value => !value)}>
        <SlidersHorizontal size={16} aria-hidden="true" />
        <span>{t('filters.toggle')}</span>
        {chips.length > 0 && <span className="filter-toolbar-badge" aria-label={t('filters.active', { count: chips.length })}>{chips.length}</span>}
      </button>}
      {trailing && <div className="filter-toolbar-trailing">{trailing}</div>}
    </div>
    {children && <div id={panelId} className="filter-toolbar-panel data-view-controls" hidden={!open}>{children}</div>}
    {(chips.length > 0 || isFiltered || note) && <div className="filter-toolbar-summary">
      {chips.map(chip => <span className="filter-chip" key={chip.id}>
        {chip.label}
        <button type="button" className="filter-chip-remove" aria-label={t('filters.remove', { name: chip.label })} title={t('filters.remove', { name: chip.label })}
          onClick={chip.onRemove}><X size={14} aria-hidden="true" /></button>
      </span>)}
      {isFiltered && onClear && <ActionButton variant="quiet" label={t('views.clearFilters')} onClick={onClear} />}
      {note && <p className="filter-toolbar-note">{note}</p>}
    </div>}
  </>;
  const classes = `filter-toolbar ${className}`.trim();
  if (!onSubmit) return <section className={classes} data-sticky={sticky || undefined} role="group" aria-label={label} ref={root as React.RefObject<HTMLElement>}>{body}</section>;
  return <form className={classes} data-sticky={sticky || undefined} aria-label={label} ref={root as React.RefObject<HTMLFormElement>}
    onSubmit={(event: FormEvent) => { event.preventDefault(); onSubmit(); }}>{body}</form>;
}

/** A label above one control inside the Filters panel. */
export function FilterField({ label, children }: { label: string; children: ReactNode }) {
  return <label><span>{label}</span>{children}</label>;
}

/** One select with its compact caption inside the Filters panel; the options are its children. */
export function FilterSelect({ label, children, ...props }: Omit<ComponentProps<'select'>, 'className' | 'style' | 'multiple' | 'size' | 'children'> & { label: string; children: ReactNode }) {
  return <FilterField label={label}><select {...props}>{children}</select></FilterField>;
}
