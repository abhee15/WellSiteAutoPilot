import { StatusIndicator } from '../components/Status';
import type { StatusTone } from '../components/Status';
import { t } from '../localization';

/**
 * The parts of a logic row: one row for a logic that ran, or proposed, for several assets, with the assets under it
 * (ADR-017). Runs and Recommendations draw it the same way: a summary of how the assets stand, then a toggle that
 * names how many assets and opens or closes their rows.
 */
export type LogicRowCounts = {
  failed?: number;
  awaiting?: number;
  ready?: number;
  pending?: number;
  healthy?: number;
  expired?: number;
  decided?: number;
};

const PARTS: ReadonlyArray<[keyof LogicRowCounts, StatusTone, (count: number) => string]> = [
  ['failed', 'error', (count) => t('logicRow.failed', { count })],
  ['awaiting', 'warning', (count) => t('logicRow.awaiting', { count })],
  ['ready', 'warning', (count) => t('logicRow.ready', { count })],
  ['pending', 'neutral', (count) => t('logicRow.pending', { count })],
  ['healthy', 'success', (count) => t('logicRow.healthy', { count })],
  ['expired', 'neutral', (count) => t('logicRow.expired', { count })],
  ['decided', 'neutral', (count) => t('logicRow.decided', { count })],
];

/** How the logic's assets stand, worst first; a count of zero is left out. */
export function LogicRowSummary({ counts }: { counts: LogicRowCounts }) {
  return (
    <span className="run-logic-summary">
      {PARTS.filter(([key]) => (counts[key] ?? 0) > 0).map(([key, tone, label]) => (
        <StatusIndicator key={key} tone={tone} label={label(counts[key]!)} />
      ))}
    </span>
  );
}

/** Opens or closes the logic's asset rows; it reads "3 assets" and its accessible name says which logic. */
export function LogicRowToggle({
  open,
  assetCount,
  label,
  onToggle,
}: {
  open: boolean;
  assetCount: number;
  /** The accessible name, which names the logic and whether pressing shows or hides its assets. */
  label: string;
  onToggle: () => void;
}) {
  return (
    <button type="button" className="run-fold-toggle" aria-expanded={open} aria-label={label} onClick={onToggle}>
      <strong>{t('logicRow.assets', { count: assetCount })}</strong>
    </button>
  );
}
