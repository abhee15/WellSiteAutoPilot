import { parseRules } from '../../src/views/rulesModel';
import type { RulesModel } from '../../src/views/rulesModel';

// The draft the Flow drawing is sized on (ADR-013's spike): 12 steps (2 settings, a check, 3 calculations two levels
// deep, 6 rules) making 3 decisions, with a run state one rule writes and another reads.
const rule = (id: string, when: string, decision: string, extra: object = {}) => ({
  id,
  when,
  reason: id + '.',
  outcomeCode: id.toUpperCase(),
  title: null,
  recommend: null,
  decision,
  ...extra,
});
export const flowDraft = parseRules(
  JSON.stringify({
    parameters: [
      { id: 'LowFill', unit: '%', default: 70, minimum: 0, maximum: 100, assignable: true },
      { id: 'MaxSpeed', unit: 'spm', default: 9, minimum: 1, maximum: 12, assignable: true },
    ],
    state: [{ name: 'LastSpeed', kind: 'number' }],
    audits: [{ id: 'Range', onFail: { outcomeCode: 'HOLD' }, check: 'Fill >= 0 and Fill <= 100' }],
    calculations: [
      { id: 'Gap', expression: 'LowFill - Fill', unit: '%' },
      { id: 'Slack', expression: 'MaxSpeed - Speed', unit: 'spm' },
      { id: 'Starved', expression: 'Gap > 10 and Slack < 1', unit: null, kind: 'bool' },
    ],
    decisions: [{ id: 'Speed' }, { id: 'Alarm' }, { id: 'Report' }],
    rules: [
      rule('SlowDown', 'Starved', 'Speed', {
        recommend: {
          setpoint: 'PumpSpeed',
          valueExpression: 'Speed - 1',
          unit: 'spm',
          currentValue: 'Speed',
          minimum: 2,
          maximum: null,
          maximumChange: null,
          maximumFrom: 'MaxSpeed',
        },
        set: { LastSpeed: 'Speed' },
      }),
      rule('Raise', 'Gap > 20', 'Alarm'),
      rule('Changed', 'hasPrevious(LastSpeed) and Speed != previous(LastSpeed)', 'Report'),
      rule('Hold', 'true', 'Speed'),
      rule('Quiet', 'true', 'Alarm'),
      rule('Steady', 'true', 'Report'),
    ],
  }),
) as RulesModel;
export const flowInputs = ['Fill', 'Speed', 'Runtime'];
