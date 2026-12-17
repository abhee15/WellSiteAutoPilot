import { CircleAlert } from 'lucide-react';
import { t } from '../localization';

/** The parts of a module an author works through, in the order the outline lists them. */
export type AuthoringSection = 'inputs' | 'parameters' | 'audits' | 'calculations' | 'rules' | 'state' | 'tests';
export const outline: {
  id: AuthoringSection;
  label:
    | 'flow.outlineInputs'
    | 'flow.outlineParameters'
    | 'flow.outlineAudits'
    | 'flow.outlineCalculations'
    | 'flow.outlineRules'
    | 'flow.outlineState'
    | 'flow.outlineTests';
}[] = [
  { id: 'inputs', label: 'flow.outlineInputs' },
  { id: 'parameters', label: 'flow.outlineParameters' },
  { id: 'audits', label: 'flow.outlineAudits' },
  { id: 'calculations', label: 'flow.outlineCalculations' },
  { id: 'rules', label: 'flow.outlineRules' },
  { id: 'state', label: 'flow.outlineState' },
  { id: 'tests', label: 'flow.outlineTests' },
];

/**
 * The list of a module's parts beside the step editor: each part with how many items it holds and whether any of them
 * needs attention. Workflow uses it to pick the section to edit; other views of the same module can use it to jump to
 * a part. Selecting a part only reports the choice; the caller decides what to show.
 */
export function AuthoringOutline({
  selected,
  counts,
  problems,
  onSelect,
}: {
  selected: AuthoringSection;
  counts: Record<AuthoringSection, number>;
  problems: Partial<Record<AuthoringSection, true>>;
  onSelect: (section: AuthoringSection) => void;
}) {
  return (
    <nav className="authoring-outline" aria-label={t('flow.outline')}>
      {outline.map((item) => (
        <button
          key={item.id}
          type="button"
          className="authoring-outline-item"
          aria-pressed={selected === item.id}
          onClick={() => onSelect(item.id)}
        >
          <span>{t(item.label)}</span>
          <span className="authoring-outline-meta">
            {problems[item.id] && (
              <>
                <CircleAlert className="authoring-problem" size={16} aria-hidden="true" />
                <span className="visually-hidden">{t('flow.outlineNeedsAttention')}</span>
              </>
            )}
            {item.id !== 'tests' && <span className="authoring-count">{counts[item.id]}</span>}
          </span>
        </button>
      ))}
    </nav>
  );
}
