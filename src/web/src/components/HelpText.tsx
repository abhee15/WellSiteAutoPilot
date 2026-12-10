import type { ReactNode } from 'react';
import './helpText.css';

/** A plain line of guidance beside a control: why an action is unavailable, or what to do next. It is not a Notice:
 *  a Notice is a box for an outcome or a warning. Give it an `id` and point the control at it with `aria-describedby`,
 *  so the reason is read with the control and not only found near it. */
export function HelpText({ id, children }: { id?: string; children: ReactNode }) {
  return (
    <p className="ui-help-text" id={id}>
      {children}
    </p>
  );
}
