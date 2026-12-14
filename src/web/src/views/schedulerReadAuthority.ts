import type { SchedulerReadAuthorityResponse } from '../api/generated/v1/types.gen';

export type SchedulerReadAuthoritySource = 'Unset' | 'Configuration' | 'Database';
export type ReadAuthorityMode = 'Gateway' | 'ServicePrincipal';

export type SchedulerReadAuthorityStatus = {
  mode: ReadAuthorityMode;
  servicePrincipalUserId: string | null;
  servicePrincipalIdentityName: string | null;
  servicePrincipalIsActive: boolean;
  source: SchedulerReadAuthoritySource;
  updatedAtUtc: string | null;
  updatedByUserId: string | null;
};

export type SchedulerReadAuthorityErrorKind = 'accessDenied' | 'invalid' | 'invalidResponse' | 'unavailable';

export class SchedulerReadAuthorityError extends Error {
  constructor(public readonly kind: SchedulerReadAuthorityErrorKind) {
    super(kind);
    this.name = 'SchedulerReadAuthorityError';
  }
}

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const sources: readonly SchedulerReadAuthoritySource[] = ['Unset', 'Configuration', 'Database'];
const modes: readonly ReadAuthorityMode[] = ['Gateway', 'ServicePrincipal'];

function isStatus(value: unknown): value is SchedulerReadAuthorityStatus {
  if (!value || typeof value !== 'object' || Array.isArray(value)) return false;
  const body = value as Partial<SchedulerReadAuthorityResponse>;
  return (
    typeof body.mode === 'string' &&
    modes.includes(body.mode as ReadAuthorityMode) &&
    (body.servicePrincipalUserId === null ||
      body.servicePrincipalUserId === undefined ||
      (typeof body.servicePrincipalUserId === 'string' && uuid.test(body.servicePrincipalUserId))) &&
    (body.servicePrincipalIdentityName === null ||
      body.servicePrincipalIdentityName === undefined ||
      typeof body.servicePrincipalIdentityName === 'string') &&
    typeof body.servicePrincipalIsActive === 'boolean' &&
    typeof body.source === 'string' &&
    sources.includes(body.source as SchedulerReadAuthoritySource) &&
    (body.updatedAtUtc === null || body.updatedAtUtc === undefined || typeof body.updatedAtUtc === 'string') &&
    (body.updatedByUserId === null ||
      body.updatedByUserId === undefined ||
      (typeof body.updatedByUserId === 'string' && uuid.test(body.updatedByUserId))) &&
    // A principal can only be reported active when one is actually set.
    !(body.servicePrincipalUserId == null && body.servicePrincipalIsActive)
  );
}

function toStatus(body: SchedulerReadAuthorityResponse): SchedulerReadAuthorityStatus {
  return {
    mode: body.mode as ReadAuthorityMode,
    servicePrincipalUserId: body.servicePrincipalUserId ?? null,
    servicePrincipalIdentityName: body.servicePrincipalIdentityName ?? null,
    servicePrincipalIsActive: body.servicePrincipalIsActive ?? false,
    source: body.source as SchedulerReadAuthoritySource,
    updatedAtUtc: body.updatedAtUtc ?? null,
    updatedByUserId: body.updatedByUserId ?? null,
  };
}

function classify(status: number): SchedulerReadAuthorityError {
  if (status === 401 || status === 403) return new SchedulerReadAuthorityError('accessDenied');
  if (status === 400) return new SchedulerReadAuthorityError('invalid');
  return new SchedulerReadAuthorityError('unavailable');
}

async function safeJson(response: Response): Promise<unknown> {
  try {
    return await response.json();
  } catch {
    throw new SchedulerReadAuthorityError('invalidResponse');
  }
}

export async function loadSchedulerReadAuthority(
  signal: AbortSignal,
  fetcher: typeof fetch = fetch,
): Promise<SchedulerReadAuthorityStatus> {
  let response: Response;
  try {
    response = await fetcher('/api/v1/security/scheduler-read-authority', {
      credentials: 'same-origin',
      cache: 'no-store',
      signal,
    });
  } catch (error) {
    if (signal.aborted) throw error;
    throw new SchedulerReadAuthorityError('unavailable');
  }
  if (!response.ok) throw classify(response.status);
  const body = await safeJson(response);
  if (!isStatus(body)) throw new SchedulerReadAuthorityError('invalidResponse');
  return toStatus(body as SchedulerReadAuthorityResponse);
}

/** Saves the principal, or clears it with `servicePrincipalUserId === null`. */
export async function saveSchedulerReadAuthority(
  servicePrincipalUserId: string | null,
  signal: AbortSignal,
  fetcher: typeof fetch = fetch,
): Promise<SchedulerReadAuthorityStatus> {
  if (servicePrincipalUserId !== null && !uuid.test(servicePrincipalUserId)) {
    throw new SchedulerReadAuthorityError('invalid');
  }
  let response: Response;
  try {
    response = await fetcher('/api/v1/security/scheduler-read-authority', {
      method: 'PUT',
      credentials: 'same-origin',
      cache: 'no-store',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ servicePrincipalUserId }),
      signal,
    });
  } catch (error) {
    if (signal.aborted) throw error;
    throw new SchedulerReadAuthorityError('unavailable');
  }
  if (!response.ok) throw classify(response.status);
  const body = await safeJson(response);
  if (!isStatus(body)) throw new SchedulerReadAuthorityError('invalidResponse');
  const result = toStatus(body as SchedulerReadAuthorityResponse);
  if (result.servicePrincipalUserId !== servicePrincipalUserId) {
    throw new SchedulerReadAuthorityError('invalidResponse');
  }
  return result;
}
