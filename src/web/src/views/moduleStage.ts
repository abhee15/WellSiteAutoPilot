import type { GuidedModuleDraftResponse } from '../api/generated/v1';

export type ModuleStage = 'notStarted' | 'inProgress' | 'review' | 'approved';

/** Identifies one version of a module: an installed version is immutable, but the module can have newer drafts. */
export const moduleVersionKey = (moduleId: string, version: string | undefined) => `${moduleId}@${version ?? ''}`;

/**
 * Where a module is in its life. Approved means this exact version of the module is installed; in review means
 * the draft has a submission waiting for a reviewer. The owner-visible review summary is authoritative for the
 * current authoring lifecycle; the installed-version set retains compatibility with drafts saved before summaries.
 */
export function moduleStage(
  draft: GuidedModuleDraftResponse,
  module: { moduleId?: string; version?: string },
  installedVersions: ReadonlySet<string> | null,
): ModuleStage {
  if (draft.latestReview?.status === 'Approved') return 'approved';
  if (module.moduleId && installedVersions?.has(moduleVersionKey(module.moduleId, module.version))) return 'approved';
  if (draft.latestReview?.status === 'InReview') return 'review';
  // Code written offline arrives built, so it is in progress from its first revision.
  return draft.rulesJson || draft.codeRuntime ? 'inProgress' : 'notStarted';
}
