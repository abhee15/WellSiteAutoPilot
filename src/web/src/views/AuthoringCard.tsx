import type { ReactNode } from 'react';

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
