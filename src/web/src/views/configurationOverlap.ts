import type { ConfiguredLogicResponse } from '../api/generated/v1/types.gen';

/** Modes that act on an asset: one active configuration of a module per asset among them. Shadow never conflicts. */
const ACTING_MODES = new Set(['Recommendation', 'Autonomous']);

/**
 * The other configurations whose active revision already runs this module on one of these assets in Recommendation
 * or Autonomous mode, by name. It is the server's activation rule, worked out from the configurations this person
 * can read, so the page can say why activation is blocked before anyone presses it. The server still decides, over
 * every configuration.
 */
export function activeModuleOverlaps(
  configurations: readonly ConfiguredLogicResponse[],
  target: {
    configurationId?: string | null;
    moduleId?: string | null;
    mode?: string | null;
    assetIds: Iterable<string>;
  },
): string[] {
  const assetIds = new Set(target.assetIds);
  if (!target.moduleId || !ACTING_MODES.has(target.mode ?? '') || assetIds.size === 0) return [];
  const names = new Set<string>();
  for (const other of configurations) {
    if (other.id === target.configurationId) continue;
    for (const revision of other.revisions ?? []) {
      if (revision.status !== 'Active' || revision.moduleId !== target.moduleId) continue;
      if (!ACTING_MODES.has(revision.mode ?? '')) continue;
      if ((revision.assetBindings ?? []).some((binding) => binding.assetId && assetIds.has(binding.assetId)))
        names.add(other.name ?? other.id ?? '');
    }
  }
  return [...names].sort();
}
