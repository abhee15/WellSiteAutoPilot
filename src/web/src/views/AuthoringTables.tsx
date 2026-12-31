import { useState } from 'react';
import { Plus, Trash2 } from 'lucide-react';
import { ActionButton } from '../components/ActionButton';
import { DataTable } from '../components/DataTable';
import { SelectField, TextAreaField, TextField } from '../components/FormFields';
import { Notice } from '../components/Notice';
import { Section } from '../components/Section';
import { t } from '../localization';
import type { MessageKey } from '../localization';
import { AddNamedStep, nameProblemCopy } from './AuthoringLogic';
import { CardHead, useStepNote } from './AuthoringCard';
import { NameField, placeText, useAuthoringNames, useGuardedRemove } from './AuthoringNames';
import { ruleLimits } from './rulesContract.generated';
import { columnUses, renameTable, renameTableColumn } from './rulesReferences';
import type { UsePlace } from './rulesReferences';
import {
  addTableColumn,
  nameProblem,
  readPastedRows,
  removeTable,
  removeTableColumn,
  renameProblem,
  setTableKeyKind,
  tableKeyedByText,
  tableMatches,
  tableProblems,
  updateTable,
} from './rulesModel';
import type { RuleTable, RuleTableColumn, RulesModel, TableMatch, TableProblem } from './rulesModel';
import { isRequired, tableFields } from './fieldRequirements';

const problemCopy: Record<TableProblem, MessageKey> = {
  ...nameProblemCopy,
  columns: 'flow.tableProblemColumns',
  rows: 'flow.tableProblemRows',
  keys: 'flow.tableProblemKeys',
  values: 'flow.tableProblemValues',
  match: 'flow.tableProblemMatch',
};

const matchLabels: Record<TableMatch, MessageKey> = {
  exact: 'flow.tableMatchExact',
  below: 'flow.tableMatchBelow',
  interpolate: 'flow.tableMatchInterpolate',
};

/** The rows as the author types them: one to a line, the key then each value, separated by tabs. */
export function rowsText(table: RuleTable): string {
  return table.rows
    .map((row) =>
      [tableKeyedByText(table) ? (row.keyText ?? '') : String(row.key ?? ''), ...row.values.map(String)].join('\t'),
    )
    .join('\n');
}

/** Lookup tables of the module: engineering data its formulas read with lookup and inTable. */
export function TablesEditor({
  rules,
  inputNames,
  onChange,
}: {
  rules: RulesModel;
  inputNames: string[];
  onChange: (next: RulesModel) => void;
}) {
  const tables = rules.tables ?? [];
  return (
    <Section title={t('flow.tablesTitle')} hint={t('flow.tablesHint')}>
      {tables.length > 0 && (
        <ul className="authoring-flow-inputs">
          {tables.map((table, index) => (
            <li key={index} className="authoring-flow-input">
              <TableCard rules={rules} index={index} inputNames={inputNames} onChange={onChange} />
            </li>
          ))}
        </ul>
      )}
      {tables.length < ruleLimits.maximumTables && (
        <AddNamedStep kind="table" rules={rules} inputNames={inputNames} onChange={onChange} />
      )}
    </Section>
  );
}

/**
 * One table: its name, key column, match, value columns and rows. Shared by the Workflow list and any view that edits a
 * single step. Rows are typed or pasted one to a line, so a table copied from a spreadsheet goes in as it is, and the
 * table below shows exactly what the module keeps. The caller supplies the card's container.
 */
export function TableCard({
  rules,
  index,
  inputNames,
  onChange,
}: {
  rules: RulesModel;
  index: number;
  inputNames: string[];
  onChange: (next: RulesModel) => void;
}) {
  const names = useAuthoringNames(rules, inputNames, onChange);
  const guard = useGuardedRemove(names);
  const [columnName, setColumnName] = useState('');
  const [typed, setTyped] = useState<string | null>(null);
  const [columnUsers, setColumnUsers] = useState<{ column: string; uses: UsePlace[] } | null>(null);
  const table = rules.tables?.[index];
  const note = useStepNote(
    table?.id || t('flow.unnamed'),
    table?.note,
    (next) => table && onChange(updateTable(rules, index, { ...table, note: next })),
  );
  if (!table) return null;
  const problem = tableProblems(rules, inputNames).get(index);
  const text = tableKeyedByText(table);
  const set = (next: RuleTable) => onChange(updateTable(rules, index, next));
  const pasted = typed === null ? null : readPastedRows(table, typed);
  const newColumn = columnName.trim();
  const columnProblem =
    newColumn === ''
      ? undefined
      : nameProblem(newColumn, new Set([table.keyColumn.id, ...table.columns.map((column) => column.id)]), true);

  return (
    <>
      <CardHead
        tag={t('flow.tagTable')}
        name={table.id || t('flow.unnamed')}
        meta={[t('flow.tableRows', { count: table.rows.length })]}
        actions={
          <>
            {note.add}
            <ActionButton
              label={t('flow.removeTable')}
              icon={Trash2}
              iconOnly
              variant="quiet"
              onClick={() => guard.remove('table', table.id, () => onChange(removeTable(rules, index)))}
            />
          </>
        }
      />
      {guard.notice}
      <div className="authoring-card-body">
        <NameField
          label={t('flow.parameterName')}
          name={table.id}
          problem={problem === 'name' || problem === 'duplicate' ? problem : undefined}
          check={(name) => renameProblem(rules, 'table', inputNames, index, name)}
          onRename={(name) => onChange(renameTable(rules, inputNames, index, name))}
        />
        <SelectField
          label={t('flow.tableMatch')}
          value={table.match ?? 'exact'}
          helper={t(text ? 'flow.tableMatchText' : 'flow.tableMatchHelp')}
          error={problem === 'match' ? t(problemCopy.match) : undefined}
          onChange={(event) => {
            const match = event.target.value as TableMatch;
            set({ ...table, match: match === 'exact' ? undefined : match });
          }}
        >
          {tableMatches
            .filter((match) => !text || match === 'exact')
            .map((match) => (
              <option key={match} value={match}>
                {t(matchLabels[match])}
              </option>
            ))}
        </SelectField>
      </div>
      <Section title={t('flow.tableKeyColumn')}>
        <div className="authoring-card-body">
          <TextField
            label={t('flow.parameterName')}
            required={isRequired(tableFields, 'keyColumn', table, undefined)}
            value={table.keyColumn.id}
            maxLength={ruleLimits.maximumIdentifierLength}
            error={problem === 'columns' ? t(problemCopy.columns) : undefined}
            onChange={(event) => set({ ...table, keyColumn: { ...table.keyColumn, id: event.target.value.trim() } })}
          />
          <SelectField
            label={t('flow.tableKeyKind')}
            value={text ? 'text' : 'number'}
            onChange={(event) => set(setTableKeyKind(table, event.target.value === 'text' ? 'text' : 'number'))}
          >
            <option value="number">{t('flow.parameterKindNumber')}</option>
            <option value="text">{t('flow.tableKeyText')}</option>
          </SelectField>
          {!text && (
            <TextField
              label={t('flow.parameterUnit')}
              value={table.keyColumn.unit ?? ''}
              maxLength={32}
              onChange={(event) =>
                set({ ...table, keyColumn: { ...table.keyColumn, unit: event.target.value || undefined } })
              }
            />
          )}
        </div>
      </Section>
      <Section title={t('flow.tableColumns')}>
        <ul className="authoring-table-columns">
          {table.columns.map((column, at) => (
            <li key={at} className="authoring-card-body">
              <NameField
                label={t('flow.tableColumnName', { number: at + 1 })}
                name={column.id}
                problem={undefined}
                check={(name) =>
                  nameProblem(
                    name,
                    new Set([
                      table.keyColumn.id,
                      ...table.columns.filter((_, other) => other !== at).map((item) => item.id),
                    ]),
                    true,
                  )
                }
                onRename={(name) => onChange(renameTableColumn(rules, index, at, name))}
              />
              <TextField
                label={t('flow.tableColumnUnit', { number: at + 1 })}
                value={column.unit ?? ''}
                maxLength={32}
                onChange={(event) =>
                  set({
                    ...table,
                    columns: table.columns.map((item, other) =>
                      other === at ? { ...item, unit: event.target.value || undefined } : item,
                    ),
                  })
                }
              />
              {table.columns.length > 1 && (
                <ActionButton
                  label={t('flow.removeTableColumn', { name: column.id })}
                  icon={Trash2}
                  iconOnly
                  variant="quiet"
                  onClick={() => {
                    const uses = columnUses(rules, table.id, column.id);
                    if (uses.length > 0) return setColumnUsers({ column: column.id, uses });
                    setColumnUsers(null);
                    setTyped(null);
                    set(removeTableColumn(table, at));
                  }}
                />
              )}
            </li>
          ))}
        </ul>
        {columnUsers && (
          <Notice tone="warning" onDismiss={() => setColumnUsers(null)}>
            <p>{t('flow.removeBlocked', { name: columnUsers.column })}</p>
            <ul className="authoring-uses">
              {columnUsers.uses.map((place) => (
                <li key={placeText(place)}>{placeText(place)}</li>
              ))}
            </ul>
          </Notice>
        )}
        {table.columns.length < ruleLimits.maximumTableColumns && (
          <div className="authoring-add">
            <form
              className="authoring-flow-search"
              onSubmit={(event) => {
                event.preventDefault();
                if (newColumn === '' || columnProblem) return;
                setTyped(null);
                set(addTableColumn(table, newColumn));
                setColumnName('');
              }}
            >
              <TextField
                label={t('flow.tableNewColumn')}
                value={columnName}
                maxLength={ruleLimits.maximumIdentifierLength}
                error={columnProblem && t(problemCopy[columnProblem])}
                onChange={(event) => setColumnName(event.target.value)}
              />
              <ActionButton
                type="submit"
                icon={Plus}
                label={t('flow.addTableColumn')}
                disabled={newColumn === '' || columnProblem !== undefined}
              />
            </form>
          </div>
        )}
      </Section>
      <Section title={t('flow.tableRowsTitle')}>
        <TextAreaField
          label={t('flow.tableRowsText', {
            columns: [table.keyColumn.id, ...table.columns.map((column) => column.id)].join(', '),
          })}
          helper={pasted && pasted.unread.length > 0 ? undefined : t('flow.tableRowsHelp')}
          error={
            pasted && pasted.unread.length > 0
              ? t('flow.tableRowsUnread', { lines: pasted.unread.join(', '), count: table.columns.length })
              : problem === 'rows' || problem === 'keys' || problem === 'values'
                ? t(problemCopy[problem])
                : undefined
          }
          rows={Math.min(12, Math.max(3, table.rows.length + 1))}
          value={typed ?? rowsText(table)}
          onChange={(event) => {
            const next = readPastedRows(table, event.target.value);
            setTyped(event.target.value);
            // Only text where every line is a row reaches the module, so the table below is always what is kept.
            if (next.unread.length === 0) set({ ...table, rows: next.rows });
          }}
          onBlur={() => {
            if (pasted && pasted.unread.length === 0) setTyped(null);
          }}
        />
        <TableRows table={table} />
      </Section>
      {note.field}
    </>
  );
}

const headingOf = (column: RuleTableColumn) => column.id + (column.unit ? ' (' + column.unit + ')' : '');

/** Every row of a table as the module keeps it, with each column's unit in its heading. */
export function TableRows({ table }: { table: RuleTable }) {
  const text = tableKeyedByText(table);
  return (
    <DataTable label={t('flow.tableKept', { name: table.id })} variant="embedded">
      <thead>
        <tr>
          <th scope="col">{headingOf(table.keyColumn)}</th>
          {table.columns.map((column, at) => (
            <th key={at} scope="col">
              {headingOf(column)}
            </th>
          ))}
        </tr>
      </thead>
      <tbody>
        {table.rows.map((row, at) => (
          <tr key={at}>
            <th scope="row">{text ? row.keyText : row.key}</th>
            {row.values.map((value, column) => (
              <td key={column}>{value}</td>
            ))}
          </tr>
        ))}
      </tbody>
    </DataTable>
  );
}

/** How a table finds the row for a key, in words. */
export const matchText = (table: RuleTable) => t(matchLabels[table.match ?? 'exact']);
