// Gap 9 (P220): one description per step kind says which fields Save needs. This walks every field of every kind, in
// each way a step can be set up, and checks both sides read it: blanking a field the description calls required stops
// Save, blanking any other field doesn't, and the editor puts the asterisk on exactly the required fields.
import { cleanup, render } from '@testing-library/react';
import { afterEach, describe, expect, it } from 'vitest';
import { t } from '../../src/localization';
import type { MessageKey } from '../../src/localization';
import { AuthoringStepEditor } from '../../src/views/AuthoringStepEditor';
import type { AuthoringInputContext, AuthoringStep } from '../../src/views/AuthoringStepEditor';
import { blankContractManifest } from '../../src/views/contractManifest';
import {
  auditFields,
  calculationFields,
  invariantFields,
  parameterFields,
  recommendationFields,
  ruleFields,
  stateFields,
  tableFields,
} from '../../src/views/fieldRequirements';
import type { FieldDescription } from '../../src/views/fieldRequirements';
import {
  addTable,
  blankRecommendation,
  emptyRules,
  logicIncomplete,
  parameterProblems,
} from '../../src/views/rulesModel';
import type {
  RuleAudit,
  RuleCalculation,
  RuleInvariant,
  RuleItem,
  RuleParameter,
  RuleRecommendation,
  RuleStateItem,
  RuleTable,
  RulesModel,
} from '../../src/views/rulesModel';

afterEach(cleanup);

const inputNames = ['Pressure', 'Status'];

const blocksSave = (model: RulesModel) =>
  logicIncomplete(model, inputNames) || parameterProblems(model, inputNames).size > 0;

const rule = (id: string, patch: Partial<RuleItem> = {}): RuleItem => ({
  id,
  when: 'Pressure > 10',
  reason: 'Pressure is high',
  outcomeCode: 'HIGH',
  title: null,
  recommend: null,
  ...patch,
});

const measured: RuleRecommendation = {
  ...blankRecommendation,
  setpoint: 'Speed',
  valueExpression: 'Pressure / 2',
  currentValue: 'Pressure',
  maximumChange: 5,
};
const unlimited: RuleRecommendation = { ...blankRecommendation, setpoint: 'Speed', valueExpression: '3' };
const member = (setpoint: string): RuleRecommendation => ({
  ...blankRecommendation,
  setpoint,
  valueExpression: '1',
  currentValue: 'Pressure',
});
const invariant: RuleInvariant = { id: 'Sum', expression: 'Fast + Slow < 10', reason: 'Too much', outcomeCode: 'HELD' };

const settings: RuleParameter[] = [
  { id: 'Limit', unit: null, default: 5, minimum: null, maximum: null, assignable: false },
  { id: 'Spare', unit: null, default: null, minimum: null, maximum: null, assignable: false, optional: true },
  {
    id: 'Mode',
    unit: null,
    default: null,
    minimum: null,
    maximum: null,
    assignable: false,
    kind: 'enum',
    values: ['a'],
  },
  { id: 'On', unit: null, default: 1, minimum: null, maximum: null, assignable: false, kind: 'bool' },
];

const audits: RuleAudit[] = [
  { id: 'Running', elements: ['Status'], expected: 'On', onFail: { outcomeCode: 'STOPPED' } },
  { id: 'Sane', check: 'Pressure > 0', onFail: { outcomeCode: 'BAD', alarm: { id: 'A1', action: 'set' } } },
];

const table: RuleTable = addTable(emptyRules, 'Curve').tables![0]!;

const complete: RulesModel = {
  parameters: settings,
  calculations: [{ id: 'Ratio', expression: 'Pressure / 2', unit: null } as RuleCalculation],
  rules: [
    rule('Report'),
    rule('Single', { recommend: measured, alarm: { id: 'A2', action: 'set' } }),
    rule('Free', { recommend: unlimited }),
    rule('Pair', { group: { members: [member('Fast'), member('Slow')], invariants: [invariant] } }),
  ],
  audits,
  state: [{ name: 'LastFill', kind: 'number' }],
  tables: [table],
};

const withDecisions: RulesModel = {
  ...emptyRules,
  decisions: [{ id: 'Speed' }],
  rules: [rule('Decided', { decision: 'Speed' })],
};

/** How to blank each field, so the walk can see what Save makes of it. Kept to the description's own keys. */
type Blankers<Item, D> = { [Field in keyof D]: (item: Item) => Item };

const ruleBlank: Blankers<RuleItem, typeof ruleFields> = {
  id: (item) => ({ ...item, id: '' }),
  decision: (item) => ({ ...item, decision: undefined }),
  when: (item) => ({ ...item, when: '' }),
  reason: (item) => ({ ...item, reason: '' }),
  outcomeCode: (item) => ({ ...item, outcomeCode: '' }),
  alarmId: (item) => (item.alarm ? { ...item, alarm: { ...item.alarm, id: '' } } : item),
};
const recommendationBlank: Blankers<RuleRecommendation, typeof recommendationFields> = {
  setpoint: (item) => ({ ...item, setpoint: '' }),
  valueExpression: (item) => ({ ...item, valueExpression: '' }),
  currentValue: (item) => ({ ...item, currentValue: null }),
};
const invariantBlank: Blankers<RuleInvariant, typeof invariantFields> = {
  id: (item) => ({ ...item, id: '' }),
  expression: (item) => ({ ...item, expression: '' }),
  reason: (item) => ({ ...item, reason: '' }),
  outcomeCode: (item) => ({ ...item, outcomeCode: '' }),
};
const calculationBlank: Blankers<RuleCalculation, typeof calculationFields> = {
  id: (item) => ({ ...item, id: '' }),
  expression: (item) => ({ ...item, expression: '' }),
};
const auditBlank: Blankers<RuleAudit, typeof auditFields> = {
  id: (item) => ({ ...item, id: '' }),
  elements: (item) => ({ ...item, elements: [] }),
  expected: (item) => ({ ...item, expected: undefined }),
  // Setting a formula would change how the audit is written, so a listed audit keeps having none.
  check: (item) => (item.check === undefined ? item : { ...item, check: '' }),
  outcomeCode: (item) => ({ ...item, onFail: { ...item.onFail, outcomeCode: '' } }),
  alarmId: (item) =>
    item.onFail.alarm ? { ...item, onFail: { ...item.onFail, alarm: { ...item.onFail.alarm, id: '' } } } : item,
};
const stateBlank: Blankers<RuleStateItem, typeof stateFields> = { name: (item) => ({ ...item, name: '' }) };
const parameterBlank: Blankers<RuleParameter, typeof parameterFields> = {
  id: (item) => ({ ...item, id: '' }),
  values: (item) => (item.kind === 'enum' ? { ...item, values: [], defaultValue: undefined } : item),
  default: (item) => (item.kind === 'enum' || item.kind === 'bool' ? item : { ...item, default: null }),
};
const tableBlank: Blankers<RuleTable, typeof tableFields> = {
  id: (item) => ({ ...item, id: '' }),
  keyColumn: (item) => ({ ...item, keyColumn: { ...item.keyColumn, id: '' } }),
};

interface Place<Item, Context> {
  label: string;
  item: Item;
  context: Context;
  put: (next: Item) => RulesModel;
}

function walk<Item, Context, D extends FieldDescription<Item, Context>>(
  description: D,
  blankers: Blankers<Item, D>,
  places: Place<Item, Context>[],
) {
  expect(Object.keys(blankers).sort()).toEqual(Object.keys(description).sort());
  for (const place of places) {
    for (const field of Object.keys(description) as (keyof D & string)[]) {
      const required = description[field].required(place.item, place.context);
      expect({ at: place.label, field, blocks: blocksSave(place.put(blankers[field](place.item))) }).toEqual({
        at: place.label,
        field,
        blocks: required,
      });
    }
  }
}

const putRule = (model: RulesModel, index: number) => (next: RuleItem) => ({
  ...model,
  rules: model.rules.map((item, at) => (at === index ? next : item)),
});

describe('the field descriptions and Save agree', () => {
  it('starts from logic that saves', () => {
    expect(blocksSave(complete)).toBe(false);
    expect(blocksSave(withDecisions)).toBe(false);
  });

  it('for rules, with and without decisions, alarms and setpoint changes', () => {
    walk(ruleFields, ruleBlank, [
      ...complete.rules.map((item, index) => ({
        label: item.id,
        item,
        context: { decisions: false },
        put: putRule(complete, index),
      })),
      { label: 'Decided', item: withDecisions.rules[0]!, context: { decisions: true }, put: putRule(withDecisions, 0) },
    ]);
  });

  it('for a setpoint change on its own, with and without a change limit, and in a group', () => {
    const single = (index: number) => (next: RuleRecommendation) =>
      putRule(complete, index)({ ...complete.rules[index]!, recommend: next });
    const pair = complete.rules[3]!;
    const inPair = (at: number) => (next: RuleRecommendation) =>
      putRule(
        complete,
        3,
      )({
        ...pair,
        group: { ...pair.group!, members: pair.group!.members.map((item, i) => (i === at ? next : item)) },
      });
    walk(recommendationFields, recommendationBlank, [
      { label: 'limited', item: measured, context: { inGroup: false }, put: single(1) },
      { label: 'unlimited', item: unlimited, context: { inGroup: false }, put: single(2) },
      { label: 'group member', item: pair.group!.members[0]!, context: { inGroup: true }, put: inPair(0) },
    ]);
  });

  it("for a group's invariants", () => {
    const pair = complete.rules[3]!;
    walk(invariantFields, invariantBlank, [
      {
        label: 'Sum',
        item: invariant,
        context: undefined,
        put: (next) => putRule(complete, 3)({ ...pair, group: { ...pair.group!, invariants: [next] } }),
      },
    ]);
  });

  it('for calculations, audits written both ways, state, settings of every kind and tables', () => {
    walk(calculationFields, calculationBlank, [
      {
        label: 'Ratio',
        item: complete.calculations[0]!,
        context: undefined,
        put: (next) => ({ ...complete, calculations: [next] }),
      },
    ]);
    walk(
      auditFields,
      auditBlank,
      audits.map((item, index) => ({
        label: item.id,
        item,
        context: undefined,
        put: (next: RuleAudit) => ({ ...complete, audits: audits.map((a, at) => (at === index ? next : a)) }),
      })),
    );
    walk(stateFields, stateBlank, [
      {
        label: 'LastFill',
        item: complete.state![0]!,
        context: undefined,
        put: (next) => ({ ...complete, state: [next] }),
      },
    ]);
    walk(
      parameterFields,
      parameterBlank,
      settings.map((item, index) => ({
        label: item.id,
        item,
        context: undefined,
        put: (next: RuleParameter) => ({
          ...complete,
          parameters: settings.map((p, at) => (at === index ? next : p)),
        }),
      })),
    );
    walk(tableFields, tableBlank, [
      { label: 'Curve', item: table, context: undefined, put: (next) => ({ ...complete, tables: [next] }) },
    ]);
  });
});

/** The label each field has in its editor; null where the field is named in the add box, not in the step's card. */
type Labels<D> = { [Field in keyof D]: MessageKey | null };

const ruleLabels: Labels<typeof ruleFields> = {
  id: 'flow.parameterName',
  decision: 'flow.ruleDecision',
  when: 'flow.when',
  reason: 'flow.reason',
  outcomeCode: 'flow.outcomeCode',
  alarmId: 'flow.alarmId',
};
const recommendationLabels: Labels<typeof recommendationFields> = {
  setpoint: 'flow.setpoint',
  valueExpression: 'flow.suggestedValue',
  currentValue: 'flow.currentValue',
};
const invariantLabels: Labels<typeof invariantFields> = {
  id: null,
  expression: 'flow.invariantMustHold',
  reason: 'flow.reason',
  outcomeCode: 'flow.outcomeCode',
};
const calculationLabels: Labels<typeof calculationFields> = { id: 'flow.parameterName', expression: 'flow.expression' };
const auditLabels: Labels<typeof auditFields> = {
  id: null,
  elements: 'flow.auditElements',
  expected: 'flow.auditExpected',
  check: 'flow.auditCheck',
  outcomeCode: 'flow.outcomeCode',
  alarmId: 'flow.alarmId',
};
const stateLabels: Labels<typeof stateFields> = { name: 'flow.parameterName' };
const parameterLabels: Labels<typeof parameterFields> = {
  id: 'flow.parameterName',
  values: 'flow.parameterValues',
  default: 'flow.parameterDefault',
};

function expected<Item, Context, D extends FieldDescription<Item, Context>>(
  description: D,
  labels: Labels<D>,
  item: Item,
  context: Context,
): string[] {
  return (Object.keys(description) as (keyof D & string)[]).flatMap((field) => {
    const key = labels[field];
    return key !== null && description[field].required(item, context) ? [t(key)] : [];
  });
}

const noInputs: AuthoringInputContext = {
  manifest: blankContractManifest('M1', 'any'),
  externalSources: [],
  hints: [],
  onEdit: () => undefined,
  onHint: () => undefined,
};

function marked(step: AuthoringStep, model: RulesModel): string[] {
  const { container } = render(
    <AuthoringStepEditor
      step={step}
      rules={model}
      inputNames={inputNames}
      inputs={noInputs}
      onChange={() => undefined}
    />,
  );
  const labels = [...container.querySelectorAll('.ui-field-mark-required')].map(
    (mark) => mark.closest('label')?.textContent?.trim() ?? '',
  );
  cleanup();
  return labels.sort();
}

describe('the editors mark exactly the required fields', () => {
  it('in each rule', () => {
    complete.rules.forEach((item, index) => {
      const own = expected(ruleFields, ruleLabels, item, { decisions: false });
      const changes = item.recommend
        ? expected(recommendationFields, recommendationLabels, item.recommend, { inGroup: false })
        : item.group
          ? [
              ...item.group.members.flatMap((m) =>
                expected(recommendationFields, recommendationLabels, m, { inGroup: true }),
              ),
              ...(item.group.invariants ?? []).flatMap((i) => expected(invariantFields, invariantLabels, i, undefined)),
            ]
          : [];
      expect({ rule: item.id, marked: marked({ kind: 'rule', index }, complete) }).toEqual({
        rule: item.id,
        marked: [...own, ...changes].sort(),
      });
    });
    expect(marked({ kind: 'rule', index: 0 }, withDecisions)).toEqual(
      expected(ruleFields, ruleLabels, withDecisions.rules[0]!, { decisions: true }).sort(),
    );
  });

  it('in calculations, audits, state and settings', () => {
    expect(marked({ kind: 'calculation', index: 0 }, complete)).toEqual(
      expected(calculationFields, calculationLabels, complete.calculations[0]!, undefined).sort(),
    );
    audits.forEach((item, index) =>
      expect(marked({ kind: 'audit', index }, complete)).toEqual(
        expected(auditFields, auditLabels, item, undefined).sort(),
      ),
    );
    expect(marked({ kind: 'state', index: 0 }, complete)).toEqual(
      expected(stateFields, stateLabels, complete.state![0]!, undefined).sort(),
    );
    settings.forEach((item, index) =>
      expect({ setting: item.id, marked: marked({ kind: 'parameter', index }, complete) }).toEqual({
        setting: item.id,
        marked: expected(parameterFields, parameterLabels, item, undefined).sort(),
      }),
    );
  });
});
