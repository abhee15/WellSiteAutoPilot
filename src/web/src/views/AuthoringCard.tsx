import { useEffect, useRef, useState } from 'react';
import type { ReactNode } from 'react';
import { StickyNotePlus } from 'lucide-react';
import { ActionButton } from '../components/ActionButton';
import { TextAreaField } from '../components/FormFields';
import { t } from '../localization';
import { ruleLimits } from './rulesContract.generated';

/** The head of an authoring card: a tag and name, actions that stay at the end, and one quiet line of facts below. */
export function CardHead({
  tag,
  name,
  meta = [],
  actions,
}: {
  tag: string;
  name: string;
  meta?: (string | false | null | undefined)[];
  actions?: ReactNode;
}) {
  const facts = meta.filter((item): item is string => Boolean(item));
  return (
    <div className="authoring-card-head">
      <div className="authoring-card-title">
        <span className="authoring-tag">{tag}</span>
        <span className="authoring-card-name">{name}</span>
      </div>
      {actions && <div className="authoring-card-actions">{actions}</div>}
      {facts.length > 0 && (
        <p className="authoring-card-meta">
          {facts.map((fact, index) => (
            <span key={index}>{fact}</span>
          ))}
        </p>
      )}
    </div>
  );
}

/** Text where a name in curly brackets stands for a value; the name is shown as a chip so it reads as a placeholder. */
export function PlaceholderText({ text }: { text: string }) {
  return (
    <>
      {text.split(/\{([^{}]+)\}/).map((part, index) =>
        index % 2 === 1 ? (
          <span key={index} className="authoring-placeholder">
            {part}
          </span>
        ) : (
          part
        ),
      )}
    </>
  );
}

/**
 * The note of a step: a sentence or two on why it is there, for the people who write and review the module. A run never
 * reads it. A blank note is no note, so the step writes none.
 *
 * Most steps never get a note, so an empty one takes no room: the card's head offers "Add note" beside its other
 * actions, and the box opens below the step's fields only when that is pressed (the box then has the focus) or once the
 * note has text. A written note always shows, so nobody misses it behind a closed control. A box left empty folds again
 * when it loses the focus, and Escape in an empty box folds it and gives the focus back to "Add note".
 *
 * Returns the two parts a card places: `add` goes first in `CardHead`'s actions, `field` where the note box sits. Both
 * are null when the step takes no note (`onChange` absent).
 */
export function useStepNote(
  name: string,
  note: string | undefined,
  onChange: ((next: string | undefined) => void) | undefined,
): { add: ReactNode; field: ReactNode } {
  const [adding, setAdding] = useState(false);
  const box = useRef<HTMLTextAreaElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  const backToButton = useRef(false);
  const open = Boolean(note) || adding;
  useEffect(() => {
    if (open && adding) box.current?.focus();
    if (!open && backToButton.current) {
      backToButton.current = false;
      button.current?.focus();
    }
  }, [open, adding]);
  if (!onChange) return { add: null, field: null };
  const add = open ? null : (
    <ActionButton
      ref={button}
      label={t('flow.addNote')}
      aria-label={t('flow.addNoteTo', { name })}
      icon={StickyNotePlus}
      variant="quiet"
      onClick={() => setAdding(true)}
    />
  );
  const field = open ? (
    <TextAreaField
      ref={box}
      label={t('flow.note')}
      helper={t('flow.noteHelp')}
      optional
      rows={2}
      maxLength={ruleLimits.maximumNoteLength}
      value={note ?? ''}
      onChange={(event) => onChange(event.target.value.trim() === '' ? undefined : event.target.value)}
      // While the box has the focus it stays open, even when its text is cleared, so it never vanishes under the cursor.
      onFocus={() => setAdding(true)}
      onBlur={() => setAdding(false)}
      onKeyDown={(event) => {
        if (event.key !== 'Escape' || note) return;
        event.preventDefault();
        backToButton.current = true;
        setAdding(false);
      }}
    />
  ) : null;
  return { add, field };
}
