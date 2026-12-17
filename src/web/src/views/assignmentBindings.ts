import { setupResponse } from './configuredLogicSetup';

export type AssignmentBinding = {
  requirementId: string; assetId: string; providerId: string;
  providerAssetExternalId: string; providerMappingJson: string;
};

export type AssignmentViewReference = { viewId: string; expectedRevision: number; role: string };

/**
 * How one declared input stands on one selected well. NotReported: the provider never reports it there, and the run
 * will go ahead without it because the input is optional. Unsupported: the run could not read it, so the assignment
 * cannot be saved for that well.
 */
export type AssignmentInputReadiness = 'Ready' | 'NotReported' | 'Unsupported';
export const assignmentInputReadiness = ['Ready', 'NotReported', 'Unsupported'] as const satisfies readonly AssignmentInputReadiness[];

export type AssignmentInputCheck = {
  requirementId: string; assetId: string; readiness: AssignmentInputReadiness; reasonCode: string | null;
};

export type AssignmentResolution = { dataBindings: AssignmentBinding[]; inputs: AssignmentInputCheck[] };

const reasonCodePattern = /^[A-Z][A-Z0-9_]{0,99}$/;

function isBinding(item: unknown): item is AssignmentBinding {
  if (!item || typeof item !== 'object') return false;
  const value = item as Record<string, unknown>;
  return typeof value.requirementId === 'string' && typeof value.assetId === 'string' &&
    typeof value.providerId === 'string' && typeof value.providerAssetExternalId === 'string' &&
    typeof value.providerMappingJson === 'string';
}

function isInputCheck(item: unknown): item is AssignmentInputCheck {
  if (!item || typeof item !== 'object') return false;
  const value = item as Record<string, unknown>;
  return typeof value.requirementId === 'string' && typeof value.assetId === 'string' &&
    (assignmentInputReadiness as readonly unknown[]).includes(value.readiness) &&
    (value.reasonCode === null || typeof value.reasonCode === 'string' && reasonCodePattern.test(value.reasonCode)) &&
    (value.readiness === 'Ready') === (value.reasonCode === null);
}

/**
 * The server resolves imported identities and checks every declared input against each selected well in the caller's
 * asset scope. It reports each input's readiness rather than failing on the first problem, so the form can name the
 * input and well concerned; any shape it does not recognise is refused rather than guessed at. When the targets come
 * from a View, the View is sent too, so a one-well module is checked per well rather than against the member count.
 */
export async function resolveAssignmentBindings(
  moduleManifestJson: string, targets: Record<string, string[]>, signal: AbortSignal,
  view?: AssignmentViewReference | null,
): Promise<AssignmentResolution> {
  const assetBindings = Object.entries(targets).flatMap(([role, ids]) =>
    ids.map(assetId => ({ role, assetId, parameterOverridesJson: '{}' })));
  if (!assetBindings.length) return { dataBindings: [], inputs: [] };
  const response = await fetch('/api/v1/configured-logic/resolve-inputs', {
    method: 'POST', credentials: 'same-origin', cache: 'no-store', signal,
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(view ? { moduleManifestJson, assetBindings, view } : { moduleManifestJson, assetBindings }),
  });
  const payload = await setupResponse(response, 200, false) as Record<string, unknown> | null;
  const dataBindings = payload?.dataBindings;
  const inputs = payload?.inputs;
  if (!Array.isArray(dataBindings) || !dataBindings.every(isBinding) ||
      !Array.isArray(inputs) || !inputs.every(isInputCheck) ||
      // A binding is only ever returned for an input the run can read or may leave out.
      dataBindings.some(binding => !inputs.some(input => input.requirementId === binding.requirementId &&
        input.assetId === binding.assetId && input.readiness !== 'Unsupported'))) {
    throw new Error('Invalid input resolution response');
  }
  return { dataBindings, inputs };
}
