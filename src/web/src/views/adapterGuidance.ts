import type { AdapterOperationsResponse } from '../api/generated/v1/types.gen';

/**
 * Advisory authoring guidance read from the draft adapter's own description (P222/P226). No asset exists while a module is
 * authored, so this is what the adapter publishes about its asset types, never a live check: the real asset is checked when the
 * module is configured. Nothing here is written per provider, so an adapter added later gets the same guidance from its description.
 */

/** One way an adapter sorts an asset type into classes (ForeSite sorts a well by its well type), and what each reading applies to. */
export type AssetClassGuidance = {
  resourceKind: string;
  attributeKey: string;
  label: string;
  classes: { key: string; displayName: string }[];
  /** For each "capability|quantity" this asset type reads: the classes it applies to, or null when it applies to every class. */
  appliesTo: Map<string, readonly string[] | null>;
};

const readingKey = (capabilityId: string, quantity: string) => `${capabilityId}|${quantity}`;

/** The classified asset types of the given adapters, in the order the adapters describe them. */
export function classGuidanceFrom(adapters: readonly AdapterOperationsResponse[]): AssetClassGuidance[] {
  const guidance: AssetClassGuidance[] = [];
  for (const adapter of adapters)
    for (const type of adapter.assetTypes ?? []) {
      const classification = type.classification;
      if (!type.resourceKind || !classification?.attributeKey || !classification.classes?.length) continue;
      const appliesTo = new Map<string, readonly string[] | null>();
      for (const operation of adapter.operations ?? []) {
        if (operation.resourceKind !== type.resourceKind || !operation.capabilityId || !operation.quantity) continue;
        if (operation.quantityPattern != null) continue; // A family names an example, not a reading of its own.
        const key = readingKey(operation.capabilityId, operation.quantity);
        const classes = operation.appliesTo ?? null;
        // Two operations for the same reading widen it: any that applies to every class wins, otherwise the classes add up.
        const previous = appliesTo.get(key);
        if (previous === null || classes === null) appliesTo.set(key, null);
        else appliesTo.set(key, Array.from(new Set([...(previous ?? []), ...classes])));
      }
      guidance.push({
        resourceKind: type.resourceKind,
        attributeKey: classification.attributeKey,
        label: classification.label ?? classification.attributeKey,
        classes: classification.classes.flatMap((item) =>
          item.key ? [{ key: item.key, displayName: item.displayName || item.key }] : [],
        ),
        appliesTo,
      });
    }
  return guidance;
}

/**
 * True when the adapter describes this reading for a classified asset type but not for the chosen class. A reading the adapter
 * does not describe for that asset type (a point the author names, a family member) is never second-guessed.
 */
export function implausibleForClass(
  guidance: AssetClassGuidance,
  chosenClass: string,
  capabilityId: string,
  quantity: string,
): boolean {
  if (!chosenClass) return false;
  const classes = guidance.appliesTo.get(readingKey(capabilityId, quantity));
  return classes !== undefined && classes !== null && !classes.includes(chosenClass);
}

/**
 * Whether a name is one the adapter reads as a whole-name family on this capability (CygNet reads any point by its UDC). Each
 * pattern is the adapter's own, matched against the whole name as the server does. Null when the adapter declares no family here.
 */
export function namedReadingMatcher(
  adapters: readonly AdapterOperationsResponse[],
  capabilityId: string,
): ((name: string) => boolean) | null {
  const patterns = new Set<string>();
  for (const adapter of adapters)
    for (const operation of adapter.operations ?? [])
      if (operation.capabilityId === capabilityId && operation.quantityPattern) patterns.add(operation.quantityPattern);
  if (patterns.size === 0) return null;
  const compiled = Array.from(patterns).flatMap((pattern) => {
    try {
      return [new RegExp('^(?:' + pattern + ')$')];
    } catch {
      return []; // A pattern this browser cannot read is left to the server, which checks every name again.
    }
  });
  return (name: string) =>
    name.length > 0 && (compiled.length === 0 || compiled.some((expression) => expression.test(name)));
}
