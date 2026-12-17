import type { GuidedSourceHintRequest } from '../api/generated/v1/types.gen';
import { parseManifest } from './contractManifest';
import { serializeRules } from './rulesModel';
import type { RulesModel } from './rulesModel';
import type { Scenario } from './AuthoringTests';

/**
 * What the authoring page edits, and so what Save stores and Revert to saved puts back. The page keeps the copy it
 * last loaded or saved and compares against it, so "unsaved" always means "Save would store something different",
 * whichever editor made the change, and undoing an edit by hand makes the page clean again.
 */
export type AuthoringContent = {
  name: string;
  manifest: string;
  hints: GuidedSourceHintRequest[];
  rules: RulesModel;
  scenarios: Scenario[];
};

/** The draft as Save sends it. The comparison below is built from the same body, so the two cannot drift apart. */
export function draftBody(content: AuthoringContent) {
  return {
    manifestJson: JSON.stringify({ ...(parseManifest(content.manifest) ?? {}), displayName: content.name.trim() }),
    sourceHints: content.hints,
    rulesJson: serializeRules(content.rules),
    scenariosJson:
      content.scenarios.length > 0 && content.rules.rules.length > 0 ? JSON.stringify(content.scenarios) : null,
  };
}

/** JSON with object keys in a fixed order, so two equal values compare equal however their keys were built up. */
export function stableJson(value: unknown): string {
  return JSON.stringify(value, (_key, item: unknown) =>
    item && typeof item === 'object' && !Array.isArray(item)
      ? Object.fromEntries(
          Object.entries(item as Record<string, unknown>).sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0)),
        )
      : item,
  );
}

const parsedOrNull = (json: string | null) => (json === null ? null : (JSON.parse(json) as unknown));

/**
 * The two parts of a draft that the page treats separately: the module definition (Submit and the live test need it
 * saved) and the test scenarios. Each is a canonical string, equal exactly when Save would store the same thing.
 */
export function contentKeys(content: AuthoringContent): { definition: string; scenarios: string } {
  const body = draftBody(content);
  return {
    definition: stableJson({
      manifest: parsedOrNull(body.manifestJson),
      // Hints are kept one per input, and the order they were set in means nothing.
      hints: [...body.sourceHints].sort((a, b) => (a.inputId ?? '').localeCompare(b.inputId ?? '')),
      rules: parsedOrNull(body.rulesJson),
    }),
    scenarios: stableJson(parsedOrNull(body.scenariosJson)),
  };
}
