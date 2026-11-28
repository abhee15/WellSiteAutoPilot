import type { GuidedModuleDraftResponse } from '../api/generated/v1';

export type ModuleStage = 'notStarted' | 'inProgress' | 'review' | 'approved';

/** Identifies one version of a module: an installed version is immutable, but the module can have newer drafts. */
export const moduleVersionKey = (moduleId: string, version: string | undefined) => `${moduleId}@${version ?? ''}`;

/**
 * Where a module is in its life. Approved means this exact version of the module is installed; in review means
 * the draft has a submission waiting for a reviewer. A set that could not be loaded is null and decides nothing, so
 * the module stays "in progress" rather than being called approved on a guess.
 */
export function moduleStage(
  draft: GuidedModuleDraftResponse,
  module: { moduleId?: string; version?: string },
  installedVersions: ReadonlySet<string> | null,
  pendingDraftIds: ReadonlySet<string> | null,
): ModuleStage {
  if (module.moduleId && installedVersions?.has(moduleVersionKey(module.moduleId, module.version))) return 'approved';
  if (draft.id && pendingDraftIds?.has(draft.id)) return 'review';
  return draft.rulesJson || draft.definition ? 'inProgress' : 'notStarted';
}
