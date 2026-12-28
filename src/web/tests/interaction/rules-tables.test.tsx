import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { RulesReview } from '../../src/views/AuthoringReview';
import { AuditsEditor } from '../../src/views/AuthoringRunState';
import { AuthoringStepEditor } from '../../src/views/AuthoringStepEditor';
import type { AuthoringInputContext } from '../../src/views/AuthoringStepEditor';
import { blankContractManifest } from '../../src/views/contractManifest';
import { checkExpression } from '../../src/views/expressionCheck';
import { flowGraph, flowNodeKey } from '../../src/views/flowGraph';
import {
  addAudit,
  addCalculation,
  addParameter,
  addTable,
  addTableColumn,
  addTableRow,
  emptyRules,
  expressionTables,
  logicProblems,
  newNameProblem,
  parseRules,
  readPastedRows,
  removeTable,
  removeTableColumn,
  serializeRules,
  setAuditForm,
  setTableKeyKind,
  tableProblems,
  updateAudit,
  updateCalculation,
  updateTable,
} from '../../src/views/rulesModel';
import type { RuleTable, RulesModel } from '../../src/views/rulesModel';
import { columnUses, renameTable, renameTableColumn, usesOf } from '../../src/views/rulesReferences';

afterEach(cleanup);

const speeds: RuleTable = {
  id: 'UnitSpeeds',
  keyColumn: { id: 'Speed', unit: 'spm' },
  columns: [
    { id: 'MaxSpeed', unit: 'spm' },
    { id: 'CornerSpeed', unit: 'rpm' },
  ],
  match: 'interpolate',
  rows: [
    { key: 2, values: [4.5, 600] },
    { key: 4, values: [6.1, 900] },
  ],
};
const models: RuleTable = {
  id: 'Models',
  keyColumn: { id: 'Model', kind: 'text' },
  columns: [{ id: 'MaxSpm', unit: 'spm' }],
  rows: [{ keyText: 'RF-1100', values: [6.5] }],
};

const withTables = (rules: RulesModel): RulesModel => ({ ...rules, tables: [speeds, models] });
const logic: RulesModel = withTables(
  updateCalculation(addCalculation(addParameter(emptyRules, 'UnitModel'), 'Corner'), 0, {
    expression: 'lookup(UnitSpeeds, CornerSpeed, Spm)',
    unit: 'rpm',
  }),
);
const inputs: AuthoringInputContext = {
  manifest: blankContractManifest('Tables', 'any'),
  externalSources: [],
  hints: [],
  onEdit: () => undefined,
  onHint: () => undefined,
};
const lastModel = (onChange: ReturnType<typeof vi.fn>) => onChange.mock.calls.at(-1)?.[0] as RulesModel;

describe('the formula check reads tables the way the server does', () => {
  const tables = expressionTables(logic);
  const check = (text: string) =>
    checkExpression(
      text,
      ['Spm', 'Fill', 'UnitModel'],
      new Map(),
      new Map([['UnitModel', 'text']]),
      new Map([
        ['Spm', 'spm'],
        ['Fill', '%'],
      ]),
      tables,
    );

  it('gives lookup the unit of its column and inTable a yes or no', () => {
    expect(check('lookup(UnitSpeeds, CornerSpeed, Spm)')).toEqual({ kind: 'number', unit: 'rpm', warnings: [] });
    expect(check('lookup((UnitSpeeds), (MaxSpeed), Spm + 1) > 0')).toMatchObject({ kind: 'boolean' });
    expect(check('inTable(Models, UnitModel)')).toEqual({ kind: 'boolean', unit: null, warnings: [] });
    expect(check('lookup(UnitSpeeds, MaxSpeed, Fill)')).toEqual({
      kind: 'number',
      unit: 'spm',
      warnings: [{ position: 0, left: '%', right: 'spm' }],
    });
  });

  it('refuses what the server refuses', () => {
    const issue = (text: string) => {
      const checked = check(text);
      return checked && 'issue' in checked ? checked.issue.code : null;
    };
    expect(issue('lookup(Nowhere, MaxSpeed, Spm)')).toBe('unknownTable');
    expect(issue('lookup(Spm, MaxSpeed, Spm)')).toBe('unknownTable');
    expect(issue('lookup(UnitSpeeds, Torque, Spm)')).toBe('unknownColumn');
    expect(issue('lookup(UnitSpeeds, Spm + 1, Spm)')).toBe('unknownColumn');
    expect(issue('lookup(UnitSpeeds, MaxSpeed, UnitModel)')).toBe('tableKey');
    expect(issue('lookup(Models, MaxSpm, Spm)')).toBe('tableKey');
    expect(issue('inTable(UnitSpeeds)')).toBe('arguments');
    expect(issue('lookup(UnitSpeeds, MaxSpeed, Spm, 1)')).toBe('arguments');
    expect(issue('UnitSpeeds + 1')).toBe('tableValue');
  });
});

describe('tables in the rules model', () => {
  it('reads and writes a table as the server does', () => {
    expect(parseRules(serializeRules(logic))).toEqual(logic);
    expect(JSON.parse(serializeRules(logic)!).tables[1]).toEqual({
      id: 'Models',
      keyColumn: { id: 'Model', kind: 'text' },
      columns: [{ id: 'MaxSpm', unit: 'spm' }],
      rows: [{ keyText: 'RF-1100', values: [6.5] }],
    });
  });

  it('names a table in the namespace of the values, and leaves no empty list behind', () => {
    expect(newNameProblem(logic, 'table', ['Spm'], 'Spm')).toBe('duplicate');
    expect(newNameProblem(logic, 'setting', [], 'UnitSpeeds')).toBe('duplicate');
    expect(newNameProblem(logic, 'table', [], 'lookup')).toBe('name');
    const added = addTable(emptyRules, 'Strokes');
    expect(added.tables?.[0]).toMatchObject({
      id: 'Strokes',
      columns: [{ id: 'Value' }],
      rows: [{ key: 0, values: [0] }],
    });
    expect(tableProblems(added, []).size).toBe(0);
    expect(removeTable(added, 0)).not.toHaveProperty('tables');
  });

  it('finds what the server refuses in a table', () => {
    const problem = (table: RuleTable) => tableProblems({ ...emptyRules, tables: [table] }, ['Spm']).get(0);
    expect(problem(speeds)).toBeUndefined();
    expect(problem(models)).toBeUndefined();
    expect(problem({ ...speeds, id: 'Spm' })).toBe('duplicate');
    expect(problem({ ...speeds, columns: [] })).toBe('columns');
    expect(problem({ ...speeds, columns: [{ id: 'Speed' }, speeds.columns[1]] })).toBe('columns');
    expect(problem({ ...models, match: 'below' })).toBe('match');
    expect(problem({ ...speeds, rows: [] })).toBe('rows');
    expect(problem({ ...speeds, rows: [{ key: 2, values: [1] }] })).toBe('values');
    expect(problem({ ...speeds, rows: [...speeds.rows].reverse() })).toBe('keys');
    expect(problem({ ...models, rows: [models.rows[0], models.rows[0]] })).toBe('keys');
    expect(logicProblems({ ...logic, tables: [{ ...speeds, rows: [] }] }, ['Spm']).tables).toBe(true);
    expect(logicProblems(logic, ['Spm']).tables).toBe(false);
  });

  it('reads rows pasted from a spreadsheet, past a header, and says which lines it could not read', () => {
    expect(readPastedRows(speeds, 'Speed\tMax\tCorner\n1\t3.5\t450\n6\t7.25\t1150\n')).toEqual({
      rows: [
        { key: 1, values: [3.5, 450] },
        { key: 6, values: [7.25, 1150] },
      ],
      unread: [],
    });
    expect(readPastedRows(speeds, '1, 3.5, 450\n2; 4\n3,x,1')).toEqual({
      rows: [{ key: 1, values: [3.5, 450] }],
      unread: [2, 3],
    });
    expect(readPastedRows(models, 'RF-900,4.5').rows).toEqual([{ keyText: 'RF-900', values: [4.5] }]);
  });

  it('keeps every row in place when columns, rows or the key change', () => {
    const wider = addTableColumn(speeds, 'Torque');
    expect(wider.rows[1].values).toEqual([6.1, 900, 0]);
    expect(removeTableColumn(wider, 0).rows[0].values).toEqual([600, 0]);
    expect(addTableRow(speeds).rows.at(-1)).toEqual({ key: 5, values: [0, 0] });
    const text = setTableKeyKind(speeds, 'text');
    expect(text).not.toHaveProperty('match');
    expect(text.keyColumn).toEqual({ id: 'Speed', kind: 'text' });
    expect(text.rows[0]).toEqual({ keyText: '2', values: [4.5, 600] });
    expect(setTableKeyKind(text, 'number').rows[1]).toEqual({ key: 4, values: [6.1, 900] });
  });
});

describe('a table is followed wherever a formula reads it', () => {
  it('renames a table and its columns in every lookup, and guards removing what a formula reads', () => {
    const renamed = renameTable(logic, ['Spm'], 0, 'Speeds');
    expect(renamed.calculations[0].expression).toBe('lookup(Speeds, CornerSpeed, Spm)');
    expect(renamed.tables?.[0].id).toBe('Speeds');
    const column = renameTableColumn(logic, 0, 1, 'Corner');
    // The calculation called Corner keeps its name: only the column of the table follows.
    expect(column.calculations[0]).toMatchObject({ id: 'Corner', expression: 'lookup(UnitSpeeds, Corner, Spm)' });
    expect(usesOf({ rules: logic }, 'table', 'UnitSpeeds')).toEqual([{ kind: 'calculation', name: 'Corner' }]);
    expect(usesOf({ rules: logic }, 'table', 'Models')).toEqual([]);
    expect(columnUses(logic, 'UnitSpeeds', 'CornerSpeed')).toEqual([{ kind: 'calculation', name: 'Corner' }]);
    expect(columnUses(logic, 'UnitSpeeds', 'MaxSpeed')).toEqual([]);
  });

  it('draws a table among the sources, with an edge to each step that reads it', () => {
    const graph = flowGraph(logic, ['Spm']);
    expect(graph.nodes.find((node) => node.key === flowNodeKey('table', 'UnitSpeeds'))).toMatchObject({ column: 0 });
    expect(graph.edges).toContainEqual({
      from: flowNodeKey('table', 'UnitSpeeds'),
      to: flowNodeKey('calculation', 'Corner'),
      kind: 'reads',
    });
    expect(graph.edges.some((edge) => edge.from === flowNodeKey('table', 'Models'))).toBe(false);
  });
});

describe('the table editor', () => {
  it('takes rows typed or pasted one to a line, and keeps the last complete rows while a line is unfinished', () => {
    const onChange = vi.fn();
    render(
      <AuthoringStepEditor
        step={{ kind: 'table', index: 0 }}
        rules={logic}
        inputNames={['Spm']}
        inputs={inputs}
        onChange={onChange}
      />,
    );
    const rows = screen.getByLabelText('One row per line: Speed, MaxSpeed, CornerSpeed');
    fireEvent.change(rows, { target: { value: '1\t3.5\t450\n2\t4.5\t600\n4\t6.1\t900' } });
    expect(lastModel(onChange).tables?.[0].rows).toHaveLength(3);
    const calls = onChange.mock.calls.length;
    fireEvent.change(rows, { target: { value: '1\t3.5\t450\n2\t4.5' } });
    expect(onChange.mock.calls.length).toBe(calls);
    expect(screen.getByText(/Line 2 needs a key and 2 numbers/)).toBeTruthy();
    expect(screen.getByRole('table', { name: 'Rows of UnitSpeeds' })).toBeTruthy();
  });

  it('refuses to remove a column a formula reads, and names the formula', () => {
    const onChange = vi.fn();
    render(
      <AuthoringStepEditor
        step={{ kind: 'table', index: 0 }}
        rules={logic}
        inputNames={['Spm']}
        inputs={inputs}
        onChange={onChange}
      />,
    );
    fireEvent.click(screen.getByRole('button', { name: 'Remove column CornerSpeed' }));
    expect(onChange).not.toHaveBeenCalled();
    expect(screen.getByText('Calculation Corner')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Remove column MaxSpeed' }));
    expect(lastModel(onChange).tables?.[0].columns.map((column) => column.id)).toEqual(['CornerSpeed']);
  });

  it('shows every table in full in the review', () => {
    const changed = updateTable(logic, 0, { note: 'Made-up numbers.' });
    render(<RulesReview rulesJson={serializeRules(changed)!} />);
    expect(screen.getByRole('table', { name: 'Rows of UnitSpeeds' })).toBeTruthy();
    expect(screen.getByText('Made-up numbers.')).toBeTruthy();
    expect(screen.getByRole('table', { name: 'Rows of Models' })).toBeTruthy();
  });
});

describe('the formula palette', () => {
  it("offers each of a table's value columns as the start of the lookup that reads it", () => {
    const onChange = vi.fn();
    const rules: RulesModel = updateAudit(
      setAuditForm(addAudit({ ...emptyRules, tables: [speeds] }, 'Speeds'), 0, 'formula'),
      0,
      {
        check: 'Spm > 0',
        onFail: { outcomeCode: 'HOLD' },
      },
    );
    render(<AuditsEditor rules={rules} inputNames={['Spm']} onChange={onChange} />);
    const fold = screen.getByText('Values and functions').closest('details');
    fold!.open = true;
    fireEvent(fold!, new Event('toggle'));
    fireEvent.change(screen.getByRole('searchbox', { name: 'Find a value or function' }), {
      target: { value: 'speeds.' },
    });
    const palette = within(screen.getByRole('group', { name: 'Values and functions' }));
    expect(palette.getAllByRole('button').map((button) => button.textContent)).toEqual([
      'UnitSpeeds.MaxSpeed',
      'UnitSpeeds.CornerSpeed',
    ]);
    fireEvent.click(palette.getByRole('button', { name: 'Read MaxSpeed from UnitSpeeds' }));
    expect((onChange.mock.calls[0]?.[0] as RulesModel).audits?.[0]?.check).toMatch(/lookup\(UnitSpeeds, MaxSpeed, $/);
  });
});
