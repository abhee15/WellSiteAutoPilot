import { afterEach, expect, it } from 'vitest';
import { cleanup, render, screen, within } from '@testing-library/react';
import { addReportedInput, alarmCapability, alarmCountUnit, alarmQuantity, blankContractManifest } from '../../src/views/contractManifest';
import { RulesReview } from '../../src/views/AuthoringReview';

afterEach(cleanup);

const rulesJson = JSON.stringify({
  parameters: [
    { id: 'MinFillage', unit: '%', default: 20, minimum: 0, maximum: 100, assignable: true },
    { id: 'TriggerCode', kind: 'enum', values: ['A', 'B'], defaultValue: 'A', assignable: false },
  ],
  calculations: [{ id: 'Average', expression: 'avg(PumpFillage, MinFillage)' }],
  rules: [
    {
      id: 'LowFillage',
      when: 'PumpFillage < MinFillage',
      reason: 'Fillage below the minimum setting',
      outcomeCode: 'LOW_FILLAGE',
      recommend: { command: 'SetSpeed', setpoint: 'Speed', valueExpression: 'Speed - 1', unit: 'Hz' },
      alarm: { id: 'LowFillageAlarm', action: 'set' },
      set: { lastAction: 'slowed' },
    },
  ],
  audits: [
    {
      id: 'MissingElements',
      elements: ['PumpFillage', 'MinFillage'],
      expected: 'PumpFillage = MinFillage',
      onFail: { outcomeCode: 'MISSING_INPUT', reason: 'An expected reading is missing', alarm: { id: 'DataGap', action: 'set' } },
    },
  ],
  state: [{ name: 'lastAction', kind: 'text' }],
  clearAlarms: ['StaleData'],
});

const evidenceJson = JSON.stringify([
  {
    name: 'Case 1',
    values: { PumpFillage: 10 },
    outcomeCode: 'LOW_FILLAGE',
    ruleId: 'LowFillage',
    proposal: { setpoint: 'Speed', suggestedValue: 44, unit: 'Hz', limited: false },
  },
]);

function manifestWithOneAlarmInput() {
  const blank = blankContractManifest('Setpoint module');
  return addReportedInput(blank, alarmCapability, alarmQuantity('3'), alarmCountUnit);
}

it('shows a reviewer the inputs, settings, audits and run-state the previous review hid, plus the commands the rules can send', () => {
  render(<RulesReview rulesJson={rulesJson} evidenceJson={evidenceJson} manifestJson={manifestWithOneAlarmInput()} />);

  // Gap 1: Inputs section, built from the reviewed manifest, was entirely missing before.
  const inputsTable = screen.getByRole('table', { name: 'Inputs' });
  expect(within(inputsTable).getByText('ActiveAlarmCount:3')).toBeTruthy();

  // Gap 1: Settings section (the module's parameters), was entirely missing before.
  const settingsTable = screen.getByRole('table', { name: 'Settings' });
  expect(within(settingsTable).getByText('MinFillage')).toBeTruthy();
  expect(within(settingsTable).getByText('TriggerCode')).toBeTruthy();

  // Gap 1: Audits section, including the audit's own alarm action, was entirely missing before.
  const auditsTable = screen.getByRole('table', { name: 'Audits, checked before the rules' });
  expect(within(auditsTable).getByText('MissingElements')).toBeTruthy();
  expect(within(auditsTable).getByText('An expected reading is missing')).toBeTruthy();
  expect(within(auditsTable).getByText('set DataGap')).toBeTruthy();

  // Gap 1: Run state and alarms section (declared state, cleared alarms and each rule's own alarm/state writes).
  expect(screen.getByText('StaleData')).toBeTruthy();
  expect(screen.getByText('set LowFillageAlarm')).toBeTruthy();
  expect(screen.getByText('lastAction = slowed')).toBeTruthy();

  // Gap 1: the setpoint commands a rule (or a group member) can send, summarised once for the whole module.
  expect(screen.getByText('SetSpeed')).toBeTruthy();

  // The existing sections (calculations, rules, scenarios) keep working.
  expect(screen.getByText('Average')).toBeTruthy();
  expect(screen.getByText('Case 1')).toBeTruthy();
});

it('shows "no commands" when no rule or group member sends one, without failing on a manifest-less review', () => {
  const noCommands = JSON.stringify({
    parameters: [],
    calculations: [],
    rules: [{ id: 'ReportOnly', when: 'true', reason: 'always reports', outcomeCode: 'OK', recommend: null }],
  });
  render(<RulesReview rulesJson={noCommands} />);
  expect(screen.queryByRole('table', { name: 'Inputs' })).toBeNull();
  expect(screen.getByText('No rule in this module writes state or sets an alarm.')).toBeTruthy();
  expect(screen.getByText('No rule in this module sends a command.')).toBeTruthy();
});
