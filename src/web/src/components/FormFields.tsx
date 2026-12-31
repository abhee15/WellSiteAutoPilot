import { useEffect, useId, useRef } from 'react';
import type { ComponentProps, ReactNode } from 'react';
import { t } from '../localization';
import './forms.css';

type Description = { label: string; helper?: string; error?: string; optional?: boolean };
/** `hideLabel` keeps the label as the field's accessible name but does not show it. Only for a field that is itself the
 *  title of what the page edits (a module's name in its own header), where a visible label above it would repeat the
 *  obvious and cost a row; every other field shows its label. */
type HiddenLabel = { hideLabel?: boolean };
type NativeInput = Omit<ComponentProps<'input'>, 'children' | 'className' | 'style' | 'type' | 'size'>;
type FieldState = { id: string; 'aria-describedby'?: string; 'aria-invalid'?: ComponentProps<'input'>['aria-invalid'] };
/**
 * How a field says whether it must be filled in. Required is an asterisk (colour plus a symbol, so colour is never the
 * only cue) and is hidden from assistive technology, which already hears `required` from the control. Optional is the
 * word itself, muted, because it is part of the label a screen reader reads. The asterisk explains itself on hover. A field with neither is neither marked required nor optional.
 * The asterisk is drawn by the stylesheet, not written in the label, so a label's text is only its name: what a test
 * finds the field by, what copying the label gives, and what the label reads as wherever it is shown without styles.
 */
export function RequirementMark({ required, optional }: { required?: boolean; optional?: boolean }) {
  if (required) return <span className="ui-field-mark ui-field-mark-required" aria-hidden="true" title={t('form.requiredKey')} />;
  // The space is a text node of its own, so the control's accessible name reads "Reason Optional", not "ReasonOptional".
  if (optional) return <>{' '}<span className="ui-field-mark ui-field-mark-optional">{t('form.optional')}</span></>;
  return null;
}

const describedBy = (...ids: (string | undefined)[]) => ids.filter(Boolean).join(' ') || undefined;

function FieldShell({ label, helper, error, id: suppliedId, required, optional, hideLabel, description, invalid, children }: Description & HiddenLabel & {
  id?: string; required?: boolean; description?: string; invalid?: FieldState['aria-invalid']; children: (state: FieldState) => ReactNode;
}) {
  const generatedId = useId();
  const id = suppliedId ?? generatedId;
  const message = error || helper;
  return <div className="ui-field" data-invalid={Boolean(error) || undefined}>
    <label className={hideLabel ? 'ui-field-label visually-hidden' : 'ui-field-label'} htmlFor={id}><span>{label}<RequirementMark required={required} optional={optional} /></span></label>
    {children({ id, 'aria-describedby': describedBy(description, message ? id + '-message' : undefined), 'aria-invalid': error ? true : invalid })}
    {message && <p className="ui-field-message" data-error={Boolean(error) || undefined} id={id + '-message'}>{message}</p>}
  </div>;
}

export function TextField({ label, helper, error, id, required, optional, hideLabel, type = 'text', 'aria-describedby': description, 'aria-invalid': invalid, ...props }: NativeInput & Description & HiddenLabel & {
  type?: 'text' | 'url' | 'email' | 'password' | 'tel' | 'date' | 'time' | 'datetime-local';
}) {
  return <FieldShell {...{ label, helper, error, id, required, optional, hideLabel, description, invalid }}>{state =>
    <input {...props} {...state} type={type} required={required} className="ui-field-control" />}</FieldShell>;
}

export function FileField({ label, helper, error, id, required, optional, 'aria-describedby': description, 'aria-invalid': invalid, ...props }: NativeInput & Description) {
  return <FieldShell {...{ label, helper, error, id, required, optional, description, invalid }}>{state =>
    <input {...props} {...state} type="file" required={required} className="ui-field-control" />}</FieldShell>;
}

export function NumberField({ label, helper, error, id, required, optional, 'aria-describedby': description, 'aria-invalid': invalid, ...props }: NativeInput & Description) {
  return <FieldShell {...{ label, helper, error, id, required, optional, description, invalid }}>{state =>
    <input {...props} {...state} type="number" required={required} className="ui-field-control" />}</FieldShell>;
}

export function TextAreaField({ label, helper, error, id, required, optional, 'aria-describedby': description, 'aria-invalid': invalid, ...props }: Omit<ComponentProps<'textarea'>, 'children' | 'className' | 'style'> & Description) {
  return <FieldShell {...{ label, helper, error, id, required, optional, description, invalid }}>{state =>
    <textarea {...props} {...state} required={required} className="ui-field-control" />}</FieldShell>;
}

export function SelectField({ label, helper, error, id, required, optional, 'aria-describedby': description, 'aria-invalid': invalid, children, ...props }: Omit<ComponentProps<'select'>, 'className' | 'style' | 'multiple' | 'size'> & Description) {
  return <FieldShell {...{ label, helper, error, id, required, optional, description, invalid }}>{state =>
    <select {...props} {...state} required={required} className="ui-field-control">{children}</select>}</FieldShell>;
}

export function CheckboxField({ label, helper, error, id: suppliedId, required, optional, 'aria-describedby': description, 'aria-invalid': invalid, ...props }: Omit<NativeInput, 'readOnly'> & Description) {
  const generatedId = useId();
  const id = suppliedId ?? generatedId;
  const message = error || helper;
  return <div className="ui-field" data-invalid={Boolean(error) || undefined}>
    <label className="ui-choice" htmlFor={id}>
      <input {...props} id={id} type="checkbox" required={required} className="ui-choice-control"
        aria-invalid={error ? true : invalid} aria-describedby={describedBy(description, message ? id + '-message' : undefined)} />
      <span>{label}<RequirementMark required={required} optional={optional} /></span>
    </label>
    {message && <p className="ui-field-message" data-error={Boolean(error) || undefined} id={id + '-message'}>{message}</p>}
  </div>;
}

/** A switch for one on or off setting, such as whether an input is required. The label names the on state. */
export function ToggleField({ label, id: suppliedId, ...props }: Omit<NativeInput, 'readOnly' | 'type' | 'role' | 'children'> & { label: string }) {
  const generatedId = useId();
  const id = suppliedId ?? generatedId;
  return <label className="ui-toggle" htmlFor={id}>
    <input {...props} id={id} type="checkbox" role="switch" className="ui-toggle-control" />
    <span>{label}</span>
  </label>;
}

export function RadioGroup({ label, helper, error, id: suppliedId, name, required, optional, disabled, value, options, onChange }: Description & {
  id?: string; name?: string; required?: boolean; disabled?: boolean; value: string | null;
  options: readonly { value: string; label: string; disabled?: boolean }[]; onChange: (value: string) => void;
}) {
  const generatedId = useId();
  const id = suppliedId ?? generatedId;
  const message = error || helper;
  return <fieldset className="ui-radio-group" disabled={disabled} aria-invalid={error ? true : undefined}
    aria-describedby={message ? id + '-message' : undefined}>
    <legend><span>{label}<RequirementMark required={required} optional={optional} /></span></legend>
    {options.map((option, index) => <label className="ui-choice" key={option.value} htmlFor={`${id}-${index}`}>
      <input id={`${id}-${index}`} className="ui-choice-control" type="radio" name={name ?? id} required={required}
        value={option.value} checked={value === option.value} disabled={option.disabled}
        onChange={() => onChange(option.value)} />
      <span>{option.label}</span>
    </label>)}
    {message && <p className="ui-field-message" data-error={Boolean(error) || undefined} id={id + '-message'}>{message}</p>}
  </fieldset>;
}

/**
 * One row of form buttons: Cancel or Discard first, the primary action last. A destructive action goes in `leading`,
 * which sits apart at the start of the row so it is never next to the primary action.
 */
export function FormActions({ children, leading }: { children: ReactNode; leading?: ReactNode }) {
  return <div className="ui-form-actions">
    {leading && <span className="ui-form-actions-leading">{leading}</span>}
    {children}
  </div>;
}

/** Existing consequential controls stay in-page; this component adds no dialog or extra workflow step. */
export function ConfirmPanel({ title, level = 4, focusOnOpen = false, children }: {
  title: string;
  /** Heading level under the surrounding panel's heading (h2 panel: 3; nested editor under an h3: 4) so levels never skip. */
  level?: 3 | 4;
  /** Moves keyboard and screen-reader focus to the heading when the panel appears. Use when the person's own action
   *  opens it (Delete -> "Delete this view?"), so the question is announced and the next Tab reaches its buttons. */
  focusOnOpen?: boolean;
  children: ReactNode;
}) {
  const id = useId();
  const heading = useRef<HTMLHeadingElement>(null);
  const Heading = level === 3 ? 'h3' : 'h4';
  useEffect(() => { if (focusOnOpen) heading.current?.focus(); }, [focusOnOpen]);
  return <section className="ui-confirm-panel" aria-labelledby={id}>
    <Heading id={id} ref={heading} tabIndex={focusOnOpen ? -1 : undefined}>{title}</Heading>{children}
  </section>;
}
