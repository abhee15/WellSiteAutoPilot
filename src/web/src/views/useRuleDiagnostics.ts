import { useEffect, useState } from 'react';
import { loadRulesDiagnostics } from './rulesDiagnosticsApi';
import type { RulesDiagnostics, RulesRequestInput } from './rulesDiagnosticsApi';

export const DIAGNOSTICS_DELAY_MS = 300;

export type RuleDiagnosticsState = {
  /** The latest answer and the exact JSON it was computed for, so a stale answer is never drawn on newer text. */
  result: (RulesDiagnostics & { forJson: string }) | null;
  failed: boolean;
};

/** Debounced, abortable diagnostics for the rules JSON. Nothing is requested before the draft is first saved. */
export function useRuleDiagnostics(
  draftId: string | undefined,
  rulesJson: string,
  inputs: RulesRequestInput[],
  enabled = true,
): RuleDiagnosticsState {
  const [state, setState] = useState<RuleDiagnosticsState>({ result: null, failed: false });
  const inputsKey = JSON.stringify(inputs);
  useEffect(() => {
    if (!draftId || !enabled) return;
    const controller = new AbortController();
    const timer = window.setTimeout(() => {
      loadRulesDiagnostics(draftId, rulesJson, JSON.parse(inputsKey) as RulesRequestInput[], controller.signal)
        .then((result) => setState({ result: { ...result, forJson: rulesJson }, failed: false }))
        .catch(() => {
          if (!controller.signal.aborted) setState((previous) => ({ ...previous, failed: true }));
        });
    }, DIAGNOSTICS_DELAY_MS);
    return () => {
      window.clearTimeout(timer);
      controller.abort();
    };
  }, [draftId, rulesJson, inputsKey, enabled]);
  return state;
}
