import type { AssetResponse, ConfiguredLogicRevisionResponse } from '../api/generated/v1/types.gen';
import type { OwnerGroup } from './assetHierarchy';
import { inputIsOptional, inputName, inputsOf } from './contractManifest';
import { inputReadFacts } from './inputPresentation';
import { assetShortLabel } from './runContext';

/** One asset the revision runs against, named as a list names an asset. */
export type RevisionTarget = {
  /** The module's role for the asset; shown only when the module declares more than one role. */
  role: string;
  assetId: string;
  label: string;
  parameterOverridesJson: string | null;
};

/** One input the module reads, by the name the module gives it, with the targets it covers. */
export type RevisionInput = {
  /** The module's own id for the input: technical detail, never the heading. */
  id: string;
  name: string;
  /** What it reads: where from, quantity behind an alias, filter, unit. Empty for an input the module no longer declares. */
  facts: string[];
  optional: boolean;
  /** Targets of the input's role it has no saved binding on, by name. Normally empty: saving needs every input bound. */
  unboundTargets: string[];
  /** Providers the input is read from, only when the revision reads from more than one; otherwise the asset says it. */
  providers: string[];
};

export type RevisionBindings = {
  targets: RevisionTarget[];
  /** True when the module declares more than one target role, so each target says which role it fills. */
  showRoles: boolean;
  inputs: RevisionInput[];
};

type Revision = Pick<ConfiguredLogicRevisionResponse, 'moduleManifestJson' | 'assetBindings' | 'dataBindings'>;

const sameRole = (a: string | null | undefined, b: string | null | undefined) =>
  (a ?? '').toLowerCase() === (b ?? '').toLowerCase();

/**
 * A saved revision's targets and inputs as people read them. The saved data bindings pair every declared input with
 * every target asset (the server derives one per input per asset, from the asset's own connection), so listing them is
 * a grid of internal ids. What a person needs is the module's inputs by name, what each reads, and the assets it runs
 * on. The connection belongs to the asset and appears only where two names could be confused (`assetShortLabel`), and a
 * provider appears only when inputs are read from more than one. Ids, roles and providers stay available to the
 * technical view through the revision itself. Nothing here assumes a provider, an asset type or a number of inputs.
 */
export function describeRevisionBindings(
  revision: Revision,
  assets: readonly AssetResponse[],
  owners: readonly OwnerGroup[],
): RevisionBindings {
  const assetBindings = (revision.assetBindings ?? []).filter((binding) => binding.assetId);
  const dataBindings = (revision.dataBindings ?? []).filter((binding) => binding.requirementId && binding.assetId);
  const label = (id: string) => assetShortLabel(id, assets, owners);
  const roles = new Set(assetBindings.map((binding) => (binding.role ?? '').toLowerCase()));
  const providers = new Set(dataBindings.map((binding) => binding.providerId ?? ''));
  const providersOf = (id: string) =>
    providers.size > 1
      ? [...new Set(dataBindings.filter((b) => b.requirementId === id).map((b) => b.providerId ?? ''))].filter(Boolean)
      : [];
  const declared = inputsOf(revision.moduleManifestJson ?? '').filter((port) => typeof port.id === 'string' && port.id);
  const inputs: RevisionInput[] = declared.map((port) => {
    const id = port.id as string;
    const bound = new Set(dataBindings.filter((b) => b.requirementId === id).map((b) => b.assetId));
    const unbound = [
      ...new Set(
        assetBindings
          .filter((binding) => sameRole(binding.role, typeof port.assetRole === 'string' ? port.assetRole : null))
          .map((binding) => binding.assetId as string)
          .filter((assetId) => !bound.has(assetId)),
      ),
    ];
    return {
      id,
      name: inputName(port) || id,
      facts: inputReadFacts(port),
      optional: inputIsOptional(port),
      unboundTargets: unbound.map(label),
      providers: providersOf(id),
    };
  });
  // A binding the pinned manifest no longer declares still ran, so it is listed under its own id rather than dropped.
  const known = new Set(declared.map((port) => port.id));
  const undeclared = [...new Set(dataBindings.map((b) => b.requirementId as string))].filter((id) => !known.has(id));
  return {
    targets: assetBindings.map((binding) => ({
      role: binding.role ?? '',
      assetId: binding.assetId as string,
      label: label(binding.assetId as string),
      parameterOverridesJson: binding.parameterOverridesJson ?? null,
    })),
    showRoles: roles.size > 1,
    inputs: [
      ...inputs,
      ...undeclared.map((id) => ({
        id,
        name: id,
        facts: [],
        optional: false,
        unboundTargets: [],
        providers: providersOf(id),
      })),
    ],
  };
}

/** The names of a revision's inputs, for a one-line summary ("AvgFillage, AvgSpm +1 more" is built by the caller). */
export const revisionInputNames = (revision: Revision): string[] =>
  describeRevisionBindings(revision, [], []).inputs.map((input) => input.name);
