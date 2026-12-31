import type { ComponentProps } from 'react';
import type { LucideIcon } from 'lucide-react';
import './loading.css';
import './searchControls.css';

export type ActionButtonProps = Omit<ComponentProps<'button'>, 'children'> & {
  label: string;
  icon?: LucideIcon;
  iconOnly?: boolean;
  busy?: boolean;
  /** `quiet` has no box until hovered: for repeated, low-emphasis icon actions such as copy. `danger` marks an action that
   *  cannot be undone, such as retiring a version. */
  variant?: 'primary' | 'secondary' | 'danger' | 'quiet';
  /** Briefly shows an outcome in colour (for example a copied check); the icon itself should change too. */
  state?: 'success' | 'error';
  controlSize?: 'standard' | 'large';
};

/** Native activation and a stable accessible name for both icon and text actions. A caller may give a longer
 *  `aria-label` that starts with the visible label ("Assign role" -> "Assign a role to Ada") for rows that repeat. */
export function ActionButton({ label, icon: Icon, iconOnly = false, busy = false,
  variant = 'secondary', state, controlSize = 'standard', disabled, type = 'button',
  className = '', title, 'aria-label': ariaLabel, ...props }: ActionButtonProps) {
  const hideText = iconOnly && Boolean(Icon);
  return <button {...props} type={type} disabled={disabled || busy} aria-label={ariaLabel ?? label}
    aria-busy={busy || undefined} title={title ?? (hideText ? label : undefined)}
    className={`ui-action-button ${variant}-button ${className}`}
    data-icon-only={hideText || undefined} data-size={controlSize} data-state={state}>
    {busy ? <span className="loading-spinner" aria-hidden="true" />
      : Icon ? <Icon size={16} aria-hidden="true" /> : null}
    <span className={hideText ? 'visually-hidden' : undefined}>{label}</span>
  </button>;
}

type ActionLinkProps = Omit<ComponentProps<'a'>, 'children' | 'href'> & {
  href: string;
  label: string;
  icon?: LucideIcon;
  /** Icon-only, as for ActionButton: the label becomes the tooltip and stays the accessible name. Only for a
   *  destination whose icon is universally understood, such as back. */
  iconOnly?: boolean;
  variant?: 'primary' | 'secondary' | 'quiet';
};

/** Navigation in an action group shares button presentation while keeping native link behavior. */
export function ActionLink({ label, icon: Icon, iconOnly = false, variant = 'secondary', className = '', title, ...props }: ActionLinkProps) {
  const hideText = iconOnly && Boolean(Icon);
  return <a {...props} title={title ?? (hideText ? label : undefined)} data-icon-only={hideText || undefined}
    className={`ui-action-button ${variant}-button ${className}`}>
    {Icon && <Icon size={16} aria-hidden="true" />}
    <span className={hideText ? 'visually-hidden' : undefined}>{label}</span>
  </a>;
}
