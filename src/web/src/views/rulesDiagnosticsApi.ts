/** Positioned problems and the names an author can use, for one rules definition (POST .../rules-diagnostics). */
export type RulesDiagnostic = {
  code: string;
  severity: string;
  message: string;
  path: string;
  start: number | null;
  end: number | null;
};
export type RulesCatalogue = {
  inputs: { name: string; unit: string | null; kind?: string; required?: boolean; values?: string[] }[];
  parameters: {
    name: string;
    unit: string | null;
    default: number | null;
    minimum: number | null;
    maximum: number | null;
    kind?: string;
    values?: string[];
    defaultValue?: string;
    optional?: boolean;
  }[];
  /** `kind` is number or bool (a yes or no); a server older than yes or no calculations sends none. */
  calculations: { name: string; unit: string | null; expression: string; kind?: string }[];
  functions: {
    name: string;
    signature: string;
    summary: string;
    minimumArguments: number;
    maximumArguments: number | null;
  }[];
  operators: { symbol: string; summary: string }[];
};
export type RulesDiagnostics = { diagnostics: RulesDiagnostic[]; catalogue: RulesCatalogue };
export type RulesRequestInput = {
  name: string;
  unit: string | null;
  kind?: 'enum';
  required?: false;
  values?: string[];
};

const object = (value: unknown): value is Record<string, unknown> =>
  !!value && typeof value === 'object' && !Array.isArray(value);

export async function loadRulesDiagnostics(
  draftId: string,
  rulesJson: string,
  inputs: RulesRequestInput[],
  signal: AbortSignal,
  fetcher: typeof fetch = fetch,
): Promise<RulesDiagnostics> {
  const response = await fetcher('/api/v1/guided-module-drafts/' + encodeURIComponent(draftId) + '/rules-diagnostics', {
    method: 'POST',
    credentials: 'same-origin',
    cache: 'no-store',
    signal,
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ rulesJson, inputs }),
  });
  if (!response.ok) throw new Error('rules-diagnostics ' + response.status);
  const body: unknown = await response.json();
  if (!object(body) || !Array.isArray(body.diagnostics) || !object(body.catalogue))
    throw new Error('rules-diagnostics shape');
  return body as unknown as RulesDiagnostics;
}
