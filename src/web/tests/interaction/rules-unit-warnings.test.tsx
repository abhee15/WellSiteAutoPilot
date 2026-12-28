import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it } from 'vitest';
import { ExpressionField } from '../../src/views/AuthoringLogic';
import { AuthoringNamesProvider } from '../../src/views/AuthoringNames';
import type { AuthoringNames } from '../../src/views/AuthoringNames';
import { AuthoringStepEditor } from '../../src/views/AuthoringStepEditor';
import type { AuthoringInputContext } from '../../src/views/AuthoringStepEditor';
import { blankContractManifest } from '../../src/views/contractManifest';
import { checkExpression } from '../../src/views/expressionCheck';
import type { ExpressionKind, ExpressionTable } from '../../src/views/expressionCheck';
import {
  addCalculation,
  addParameter,
  blankRecommendation,
  emptyRules,
  groupUnits,
  nameUnits,
  updateCalculation,
} from '../../src/views/rulesModel';
import type { RuleGroup, RulesModel } from '../../src/views/rulesModel';

afterEach(cleanup);

// The same cases run through the server's RulesUnits (RulesUnitChecks), so the editor warns where the Editor tab's
// problems do, and a change to either side fails CI until the other follows.
const fixture = JSON.parse(
  readFileSync(resolve(__dirname, '../../../../tests/fixtures/rules-unit-warnings.json'), 'utf8'),
) as {
  units: Record<string, string>;
  numberNames: string[];
  textNames: string[];
  numberState: string[];
  tables?: Record<string, { key: string | null; textKeys: boolean; columns: Record<string, string | null> }>;
  cases: { expression: string; unit: string | null; mismatches: { position: number; left: string; right: string }[] }[];
};

const units = new Map(Object.entries(fixture.units));
const names = [...fixture.numberNames, ...fixture.textNames];
const kinds = new Map<string, ExpressionKind>(fixture.textNames.map((name) => [name, 'text']));
const state = new Map<string, ExpressionKind>(fixture.numberState.map((name) => [name, 'number']));
const tables = new Map<string, ExpressionTable>(
  Object.entries(fixture.tables ?? {}).map(([name, table]) => [
    name,
    {
      columns: Object.keys(table.columns),
      textKeys: table.textKeys,
      keyUnit: table.key,
      units: new Map(
        Object.entries(table.columns).flatMap(([column, unit]) => (unit === null ? [] : [[column, unit] as const])),
      ),
    },
  ]),
);

describe('the expression check works units out the way the server does', () => {
  it.each(fixture.cases)('$expression', ({ expression, unit, mismatches }) => {
    const checked = checkExpression(expression, names, state, kinds, units, tables);
    expect(checked).toEqual({ kind: expect.any(String), unit, warnings: mismatches });
  });

  it('never turns a unit into an error, and reads no units when none are given', () => {
    expect(checkExpression('Fill + Speed', names, state, kinds)).toEqual({ kind: 'number', unit: null, warnings: [] });
    expect(checkExpression('Fill + Speed > 3', names, state, kinds, units)).toMatchObject({ kind: 'boolean' });
  });
});

describe('the units a formula can read', () => {
  const model: RulesModel = {
    ...updateCalculation(addCalculation(addParameter(addParameter(emptyRules, 'MaxFill'), 'Auto'), 'Room'), 0, {
      expression: 'MaxFill - Fill',
      unit: '%',
    }),
  };
  const withUnits: RulesModel = {
    ...model,
    parameters: [
      { ...model.parameters[0], unit: '%' },
      { ...model.parameters[1], kind: 'bool', unit: 'flag' },
    ],
    calculations: [...model.calculations, { id: 'Busy', expression: 'Fill > 50', unit: null, kind: 'bool' }],
  };

  it('come from number inputs, settings and calculations, the first declaration winning', () => {
    const found = nameUnits(
      withUnits,
      new Map([
        ['Fill', '%'],
        ['Speed', ' '],
        ['MaxFill', 'spm'],
      ]),
    );
    expect([...found]).toEqual([
      ['Fill', '%'],
      ['MaxFill', 'spm'],
      ['Room', '%'],
    ]);
  });

  it('give an action group invariant each new setpoint in its member’s unit', () => {
    const group: RuleGroup = {
      members: [
        { ...blankRecommendation, setpoint: ' VFDMin ', unit: 'spm' },
        { ...blankRecommendation, setpoint: 'VFDMax', unit: null },
        { ...blankRecommendation, setpoint: 'Fill', unit: 'spm' },
      ],
      invariants: [],
    };
    expect([...groupUnits(new Map([['Fill', '%']]), group)]).toEqual([
      ['Fill', '%'],
      ['VFDMin', 'spm'],
    ]);
  });
});

describe('a formula field points out units that don’t fit', () => {
  const field = (value: string, unit?: string | null) =>
    render(
      <ExpressionField
        label="Formula"
        value={value}
        names={names}
        state={state}
        kinds={kinds}
        units={units}
        unit={unit}
        expect="number"
        onChange={() => undefined}
      />,
    );

  it('names the units a formula mixes and where', () => {
    field('Fill + Speed');
    expect(screen.getByRole('note').textContent).toBe(
      'This mixes % with spm. Check the units. (at character 6: "+ Speed")',
    );
  });

  it('names the unit a formula works out in when it isn’t the declared one', () => {
    field('Fill + 5', 'Hz');
    expect(screen.getByRole('note').textContent).toBe('This works out in %, but its unit is Hz.');
  });

  it('says nothing when the units fit, cannot be told or the formula is wrong', () => {
    for (const [value, unit] of [
      ['Fill + MaxFill', '%'],
      ['Speed / 60', 'Hz'],
      ['Fill + 5', ' '],
      ['Fill + Speed +', null],
      ['Fill > Speed', null],
    ] as const) {
      const { unmount } = field(value, unit);
      expect(screen.queryByText(/units|its unit is/)).toBeNull();
      unmount();
    }
  });
});

describe('the step editor reads the draft’s input units', () => {
  const inputs: AuthoringInputContext = {
    manifest: blankContractManifest('Units', 'any'),
    externalSources: [],
    hints: [],
    onEdit: () => undefined,
    onHint: () => undefined,
  };
  const base = addCalculation(addParameter(emptyRules, 'MaxFill'), 'Room');
  const rules: RulesModel = {
    ...base,
    parameters: [{ ...base.parameters[0], unit: '%' }],
    calculations: [{ ...base.calculations[0], expression: 'MaxFill - Speed', unit: '%' }],
  };
  const shared: AuthoringNames = {
    usesOf: () => [],
    rename: () => undefined,
    forget: () => undefined,
    reshape: () => undefined,
    textInputs: [],
    inputUnits: new Map([['Speed', 'spm']]),
  };

  it('warns on a calculation that takes an input’s unit from a setting’s', () => {
    render(
      <AuthoringNamesProvider value={shared}>
        <AuthoringStepEditor
          step={{ kind: 'calculation', index: 0 }}
          rules={rules}
          inputNames={['Speed']}
          inputs={inputs}
          onChange={() => undefined}
        />
      </AuthoringNamesProvider>,
    );
    expect(screen.getByText(/This mixes % with spm\./)).toBeTruthy();
  });
});
