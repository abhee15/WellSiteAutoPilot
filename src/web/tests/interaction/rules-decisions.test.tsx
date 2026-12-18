import { useEffect, useState } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { TestsEditor, type Scenario } from '../../src/views/AuthoringTests';
import { DecisionResults } from '../../src/views/AuthoringDecisions';
import { RulesReview } from '../../src/views/AuthoringReview';
import { decisionChecksOf } from '../../src/views/ScenarioChecks';
import {
  addDecision,
  decisionClashes,
  decisionRemovable,
  decisionsOutcome,
  emptyRules,
  removeDecision,
  renameDecision,
  rulesOfDecision,
  setRuleDecision,
  type RulesModel,
} from '../../src/views/rulesModel';
import { addDecisionEverywhere, removeDecisionEverywhere } from '../../src/views/rulesReferences';

vi.mock('../../src/api/generated/v1/sdk.gen', () => ({
  previewGuidedModuleRules: vi.fn(),
  checkGuidedModuleRulesCases: vi.fn(),
}));

import { previewGuidedModuleRules } from '../../src/api/generated/v1/sdk.gen';

afterEach(cleanup);
beforeEach(() => vi.clearAllMocks());

const rule = (id: string, outcomeCode: string, extra: object = {}) => ({
  id,
  when: 'true',
  reason: id,
  outcomeCode,
  title: null,
  recommend: null,
  ...extra,
});

const single: RulesModel = {
  ...emptyRules,
  rules: [rule('Short', 'LOW', { reasonCode: 'SHORT' }), rule('Fine', 'OK')],
  audits: [
    {
      id: 'Missing',
      elements: ['PumpFillage'],
      expected: 'PumpFillage has a value',
      onFail: { outcomeCode: 'MISSING_INPUT', reason: 'A reading is missing' },
    },
  ],
};

const several: RulesModel = {
  ...single,
  decisions: [{ id: 'speed' }, { id: 'alarm' }],
  rules: [
    rule('Raise', 'RAISE', { decision: 'speed', reasonCode: 'HIGH' }),
    rule('Hold', 'HOLD', { decision: 'speed' }),
    rule('Warn', 'WARN', { decision: 'alarm', alarm: { id: 'FILL_LOW', action: 'set' } }),
  ],
};

describe('grouping rules into decisions', () => {
  it('turns a module that makes one decision into the first of several without changing what it does', () => {
    const next = addDecision(single, 'speed');
    expect(next.decisions).toEqual([{ id: 'speed' }]);
    expect(next.rules.map((item) => item.decision)).toEqual(['speed', 'speed']);
    expect(addDecision(next, 'alarm').decisions).toEqual([{ id: 'speed' }, { id: 'alarm' }]);
  });

  it('moves what each scenario expected onto the first decision, and leaves a scenario an audit held as it was', () => {
    const scenarios: Scenario[] = [
      { name: 'Low', values: [], settings: [], expectedOutcome: 'LOW', expectedReasonCode: 'SHORT' },
      { name: 'Missing', values: [], settings: [], expectedOutcome: 'MISSING_INPUT' },
    ];
    const next = addDecisionEverywhere({ rules: single, scenarios }, 'speed');
    expect(next.scenarios![0]).toEqual({
      name: 'Low',
      values: [],
      settings: [],
      expectedOutcome: decisionsOutcome,
      expectedReasonCode: 'NONE',
      expectedDecisions: { speed: { outcome: 'LOW', reasonCode: 'SHORT' } },
    });
    expect(next.scenarios![1]).toBe(scenarios[1]);

    // Removing that only decision again gives each scenario back what it expected before.
    const back = removeDecisionEverywhere(next, 0);
    expect(back.rules.decisions).toBeUndefined();
    expect(back.rules.rules.every((item) => item.decision === undefined)).toBe(true);
    expect(back.scenarios![0]).toEqual(scenarios[0]);
    expect(back.scenarios![1]).toEqual(scenarios[1]);
  });

  it('renames a decision with its rules, and keeps one that still has rules among several', () => {
    const renamed = renameDecision(several, 0, 'pump');
    expect(rulesOfDecision(renamed, 'pump').map(({ rule: item }) => item.id)).toEqual(['Raise', 'Hold']);
    expect(decisionRemovable(several, 0)).toBe(false);
    expect(removeDecision(several, 0)).toBe(several);
  });

  it('drops what scenarios expect of an empty decision when it is removed', () => {
    const withEmpty = addDecision(several, 'spare');
    const scenarios: Scenario[] = [
      {
        name: 'Both',
        values: [],
        settings: [],
        expectedOutcome: decisionsOutcome,
        expectedDecisions: { speed: { outcome: 'RAISE' }, spare: { outcome: 'NONE' } },
      },
    ];
    const next = removeDecisionEverywhere({ rules: withEmpty, scenarios }, 2);
    expect(next.rules.decisions).toEqual(several.decisions);
    expect(next.scenarios![0].expectedDecisions).toEqual({ speed: { outcome: 'RAISE' } });
  });

  it('moves a rule to another decision, where it is tried last', () => {
    const moved = setRuleDecision(several, 0, 'alarm');
    expect(rulesOfDecision(moved, 'alarm').map(({ rule: item }) => item.id)).toEqual(['Warn', 'Raise']);
    expect(rulesOfDecision(moved, 'speed').map(({ rule: item }) => item.id)).toEqual(['Hold']);
  });

  it('flags a rule that changes what another decision already changes', () => {
    const clashing: RulesModel = {
      ...several,
      rules: [
        ...several.rules,
        rule('AlsoWarn', 'WARN2', { decision: 'speed', alarm: { id: 'FILL_LOW', action: 'clear' } }),
      ],
    };
    expect([...decisionClashes(clashing)]).toEqual([[3, { kind: 'alarm', name: 'FILL_LOW', owner: 'alarm' }]]);
    expect(decisionClashes(several).size).toBe(0);
  });
});

describe('scenarios of a module that makes several decisions', () => {
  let latest: Scenario[] = [];

  function Harness({ initial = [] }: { initial?: Scenario[] }) {
    const [scenarios, setScenarios] = useState<Scenario[]>(initial);
    useEffect(() => {
      latest = scenarios;
    }, [scenarios]);
    return (
      <TestsEditor
        draftId="draft-1"
        revision={2}
        inputs={[{ name: 'PumpFillage', unit: '%' }]}
        rules={several}
        scenarios={scenarios}
        onAddScenario={(scenario) => setScenarios((previous) => [...previous, scenario])}
        onRemoveScenario={() => {}}
        onChangeExpected={(index, expectedOutcome) =>
          setScenarios((previous) => previous.map((item, at) => (at === index ? { ...item, expectedOutcome } : item)))
        }
        onChangeChecks={(index, checks) =>
          setScenarios((previous) => previous.map((item, at) => (at === index ? { ...item, ...checks } : item)))
        }
      />
    );
  }

  it('expects each decision made, or an audit, as the run itself, never one rule outcome', () => {
    render(<Harness initial={[{ name: 'Case', values: [], settings: [], expectedOutcome: decisionsOutcome }]} />);
    const select = screen.getByLabelText('Expected outcome') as HTMLSelectElement;
    expect([...select.options].map((option) => option.value)).toEqual([decisionsOutcome, 'MISSING_INPUT']);
    expect(screen.getByText('Each decision is checked on its own in the checks below.')).toBeTruthy();
  });

  it('shows what each decision did and keeps a run with what each decision must do', async () => {
    vi.mocked(previewGuidedModuleRules).mockResolvedValue({
      data: {
        outcomeCode: decisionsOutcome,
        ruleId: null,
        calculations: [],
        trace: [],
        decisions: [
          {
            decisionId: 'speed',
            outcomeCode: 'RAISE',
            ruleId: 'Raise',
            title: null,
            proposal: {
              setpoint: 'Speed',
              requestedValue: 9,
              suggestedValue: 8,
              unit: 'spm',
              limited: true,
              reason: 'x',
            },
            reason: 'Fillage high',
            reasonCode: 'HIGH',
          },
          { decisionId: 'alarm', outcomeCode: 'NO_RULE_MATCHED', ruleId: null, title: null, proposal: null },
        ],
      },
    } as never);
    render(<Harness />);
    await userEvent.type(screen.getByLabelText('PumpFillage (%)'), '80');
    await userEvent.click(screen.getByRole('button', { name: 'Run' }));

    expect((await screen.findByText('speed')).closest('li')!.textContent).toBe(
      'speed RAISE · Speed → 8 spm (held to the limits from 9) · Fillage high (HIGH)',
    );
    expect(screen.getByText('alarm').closest('li')!.textContent).toBe('alarm No rule matched');
    await userEvent.click(screen.getByRole('button', { name: 'Keep as scenario' }));
    expect(latest[0]).toMatchObject({
      expectedOutcome: decisionsOutcome,
      expectedDecisions: {
        speed: { outcome: 'RAISE', reasonCode: 'HIGH' },
        alarm: { outcome: 'NONE', reasonCode: 'NONE' },
      },
    });
  });

  it('lets the author change and clear what one decision must do, dropping a decision with nothing left', async () => {
    render(
      <Harness
        initial={[
          {
            name: 'Case',
            values: [],
            settings: [],
            expectedOutcome: decisionsOutcome,
            expectedDecisions: { speed: { outcome: 'RAISE' }, gone: { outcome: 'X' } },
          },
        ]}
      />,
    );
    const speed = screen.getByLabelText('Decision speed') as HTMLSelectElement;
    expect([...speed.options].map((option) => option.value)).toEqual(['', 'NONE', 'RAISE', 'HOLD']);
    await userEvent.selectOptions(speed, 'HOLD');
    await userEvent.selectOptions(screen.getByLabelText('Decision alarm reason code'), 'NONE');
    expect(latest[0].expectedDecisions).toEqual({
      speed: { outcome: 'HOLD' },
      gone: { outcome: 'X' },
      alarm: { reasonCode: 'NONE' },
    });
    await userEvent.selectOptions(screen.getByLabelText('Decision gone · no longer in the module'), '');
    await userEvent.selectOptions(speed, '');
    expect(latest[0].expectedDecisions).toEqual({ alarm: { reasonCode: 'NONE' } });
  });
});

describe('showing decisions', () => {
  it('reads each decision of a run as a check a kept scenario starts with', () => {
    expect(decisionChecksOf(undefined)).toBeUndefined();
    expect(decisionChecksOf([])).toBeUndefined();
    expect(
      decisionChecksOf([
        { decisionId: 'a', outcomeCode: 'NO_RULE_MATCHED' },
        { decisionId: 'b', outcomeCode: 'GO', reasonCode: 'WHY', groupStatus: 'held' },
      ]),
    ).toEqual({
      a: { outcome: 'NONE', reasonCode: 'NONE' },
      b: { outcome: 'GO', reasonCode: 'WHY', groupStatus: 'held' },
    });
  });

  it('shows nothing for a module that makes one decision, and each group status in words', () => {
    const { container } = render(<DecisionResults decisions={undefined} />);
    expect(container.textContent).toBe('');
    render(<DecisionResults decisions={[{ decisionId: 'a', outcomeCode: 'GO', groupStatus: 'held' }]} />);
    expect(screen.getByText('a').closest('li')!.textContent).toBe('a GO · Held');
  });

  it('shows a reviewer what each decision did and was checked to do', () => {
    const evidenceJson = JSON.stringify([
      {
        name: 'Both',
        values: { PumpFillage: 80 },
        outcomeCode: decisionsOutcome,
        ruleId: null,
        proposal: null,
        expectedDecisions: { speed: { outcome: 'RAISE', reasonCode: 'HIGH' } },
        decisions: [
          { decisionId: 'speed', outcomeCode: 'RAISE', ruleId: 'Raise', reasonCode: 'HIGH' },
          { decisionId: 'alarm', outcomeCode: 'NO_RULE_MATCHED', ruleId: null },
        ],
      },
    ]);
    render(<RulesReview rulesJson={JSON.stringify(several)} evidenceJson={evidenceJson} />);
    const table = screen.getByRole('table', { name: 'Scenarios the author ran' });
    expect(within(table).getByText('speed: RAISE (HIGH); alarm: No rule matched')).toBeTruthy();
    expect(within(table).getByText('decision speed: RAISE HIGH')).toBeTruthy();
  });
});
