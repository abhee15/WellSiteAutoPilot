import type { ReactNode } from 'react';
import './helpText.css';

/** A plain line of guidance beside a control: why an action is unavailable, or what to do next. It is not a Notice:
 *  a Notice is a box for an outcome or a warning. Give it an `id` and point the control at it with `aria-describedby`,
 *  so the reason is read with the control and not only found near it. */
export function HelpText({ id, announce = false, children }: { id?: string; announce?: boolean; children: ReactNode }) {
  // `announce`: a short outcome of the person's own action beside the control (Saved), heard politely as it appears.
  return (
    <p className="ui-help-text" id={id} role={announce ? 'status' : undefined}>
      {children}
    </p>
  );
}
