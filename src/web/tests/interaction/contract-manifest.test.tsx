import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { expect, it } from 'vitest';
import {
  addCurrentInput,
  addDailyInput,
  addHistoryInput,
  addReportedInput,
  alarmCountUnit,
  alarmQuantity,
  blankContractManifest,
  inputName,
  parseSetpointQuantity,
  peekNextInputId,
  setSetpointLocation,
  setpointQuantity,
  sourceOptionsFrom,
  windowBounds,
  windowMinutes,
  windowUnits,
} from '../../src/views/contractManifest';

// Shared with the server (SetpointQuantityFixtureChecks), so the setpoint form and the server follow one set of rules.
const setpointFixture = JSON.parse(
  readFileSync(resolve(__dirname, '../../../../tests/fixtures/setpoint-quantities.json'), 'utf8'),
) as {
  fromParts: { group: string; ordinal: number | null; elementId: string; quantity: string | null }[];
  unparseable: string[];
};

function operation(capabilityId: string, quantity: string, unit: string | null) {
  return {
    capability: 'CurrentData',
    capabilityId,
    quantity,
    unit,
    structuredSchemaId: null,
    structuredJsonSchema: null,
  };
}

it('adds a discovered production-day field as an uncertain-quality daily input, once', () => {
  const blank = blankContractManifest('Daily check');
  const added = addDailyInput(blank, 'CyclesYesterday', 'count');
  const input = (JSON.parse(added) as { dataRequirements: Record<string, unknown>[] }).dataRequirements.at(0);
  expect(input).toMatchObject({
    quantity: 'CyclesYesterday',
    canonicalUnit: 'count',
    access: 'Current',
    allowUncertainQuality: true,
    requiredCapability: 'engineering.daily',
    maximumAgeSeconds: 172800,
  });
  expect((input?.valueSchema as { schema: { type: string } }).schema.type).toBe('number');
  // A field already declared as a daily input is not duplicated, and a name that is not an identifier is refused.
  expect(addDailyInput(added, 'CyclesYesterday', 'count')).toBe(added);
  expect(addDailyInput(added, 'Cycles Yesterday', 'count')).toBe(added);
  expect(
    (JSON.parse(addDailyInput(added, 'RunTime', 'h')) as { dataRequirements: unknown[] }).dataRequirements,
  ).toHaveLength(2);
});

it('adds a window of a reading as an uncertain-quality history input, once per window and reduction', () => {
  const option = { capabilityId: 'engineering.current', quantity: 'PumpFillage', unit: '%' } as never;
  const added = addHistoryInput(blankContractManifest('Trend'), option, { amount: 60, unit: 'min' }, 'average');
  const input = (JSON.parse(added) as { dataRequirements: Record<string, unknown>[] }).dataRequirements.at(0);
  expect(input).toMatchObject({
    quantity: 'PumpFillage',
    canonicalUnit: '%',
    access: 'History',
    allowUncertainQuality: true,
    requiredCapability: 'engineering.history',
    windowMinutes: 60,
    aggregation: 'average',
    alias: 'PumpFillageAverage60m',
  });
  expect(addHistoryInput(added, option, { amount: 60, unit: 'min' }, 'average')).toBe(added);
  expect(addHistoryInput(added, option, { amount: 1, unit: 'h' }, 'average')).toBe(added);
  expect(addHistoryInput(added, option, { amount: 0, unit: 'min' }, 'average')).toBe(added);
  const more = JSON.parse(addHistoryInput(added, option, { amount: 60, unit: 'min' }, 'min')) as {
    dataRequirements: Record<string, unknown>[];
  };
  expect(more.dataRequirements.map(inputName)).toEqual(['PumpFillageAverage60m', 'PumpFillageMin60m']);
});

it('takes a history window in hours, saves it in minutes and names it the way it was given', () => {
  const option = { capabilityId: 'engineering.current', quantity: 'PumpFillage', unit: '%' } as never;
  const added = addHistoryInput(blankContractManifest('Trend'), option, { amount: 6, unit: 'h' }, 'average');
  expect((JSON.parse(added) as { dataRequirements: Record<string, unknown>[] }).dataRequirements.at(0)).toMatchObject({
    windowMinutes: 360,
    alias: 'PumpFillageAverage6h',
  });
  const blank = blankContractManifest('Trend');
  for (const window of [
    { amount: 169, unit: 'h' },
    { amount: 4, unit: 'min' },
    { amount: 10081, unit: 'min' },
    { amount: 1.5, unit: 'min' },
    { amount: Number.NaN, unit: 'h' },
  ] as const)
    expect(addHistoryInput(blank, option, window, 'average')).toBe(blank);
});

it('works a window out in minutes with the bounds and units the server publishes', () => {
  expect(windowUnits).toEqual(['min', 'h']);
  expect(windowMinutes({ amount: 1.5, unit: 'h' })).toBe(90);
  expect(windowMinutes({ amount: 168, unit: 'h' })).toBe(10080);
  expect(windowMinutes({ amount: 5, unit: 'min' })).toBe(5);
  expect(windowMinutes({ amount: 1 / 7, unit: 'h' })).toBeNull();
  expect(windowBounds('min')).toEqual({ min: 5, max: 10080 });
  expect(windowBounds('h')).toEqual({ min: 1, max: 168 });
});

it('adds a latest well test field with no pinned unit, trusting the provider, once; a setpoint still requires one', () => {
  const blank = blankContractManifest('Test');
  const added = addReportedInput(blank, 'engineering.welltest', 'Oil', null);
  const input = (JSON.parse(added) as { dataRequirements: Record<string, unknown>[] }).dataRequirements.at(0);
  expect(input).toMatchObject({
    quantity: 'Oil',
    canonicalUnit: null,
    access: 'Current',
    allowUncertainQuality: true,
    requiredCapability: 'engineering.welltest',
    maximumAgeSeconds: null,
  });
  expect(addReportedInput(added, 'engineering.welltest', 'Oil', null)).toBe(added);
  expect(addReportedInput(blank, 'engineering.setpoint', 'HiLim', ' ')).toBe(blank);
  const setpoint = JSON.parse(addReportedInput(blank, 'engineering.setpoint', 'HiLim', 'lb')) as {
    dataRequirements: Record<string, unknown>[];
  };
  expect(setpoint.dataRequirements.at(0)).toMatchObject({
    requiredCapability: 'engineering.setpoint',
    quantity: 'HiLim',
    canonicalUnit: 'lb',
  });
});

it('adds a latest-valid well test field as a distinct input from the plain latest reading', () => {
  const blank = blankContractManifest('Test');
  const latest = addReportedInput(blank, 'engineering.welltest', 'Oil', null);
  const both = addReportedInput(latest, 'engineering.welltest-valid', 'Oil', null);
  const parsed = JSON.parse(both) as { dataRequirements: Record<string, unknown>[] };
  expect(parsed.dataRequirements).toHaveLength(2);
  expect(parsed.dataRequirements[1]).toMatchObject({
    quantity: 'Oil',
    canonicalUnit: null,
    requiredCapability: 'engineering.welltest-valid',
  });
  expect(parsed.dataRequirements[0].alias).not.toBe(parsed.dataRequirements[1].alias);
  expect(addReportedInput(both, 'engineering.welltest-valid', 'Oil', null)).toBe(both);
});

it('builds an alarm count quantity the same way the ForeSite adapter parses it: bare for any type, qualified for one type', () => {
  expect(alarmQuantity('')).toBe('ActiveAlarmCount');
  expect(alarmQuantity('3')).toBe('ActiveAlarmCount:3');
  // Not digit-only, or a leading zero: the adapter would refuse to parse these, so refuse to build them too.
  expect(alarmQuantity('abc')).toBeNull();
  expect(alarmQuantity('03')).toBeNull();
});

it('adds an active-alarm-count input, with the fixed "count" unit and an Alarm-prefixed alias on a clash, once', () => {
  const blank = blankContractManifest('Alarms');
  const added = addReportedInput(blank, 'engineering.alarm', alarmQuantity(''), alarmCountUnit);
  const input = (JSON.parse(added) as { dataRequirements: Record<string, unknown>[] }).dataRequirements.at(0);
  expect(input).toMatchObject({
    quantity: 'ActiveAlarmCount',
    canonicalUnit: 'count',
    requiredCapability: 'engineering.alarm',
  });
  expect(addReportedInput(added, 'engineering.alarm', alarmQuantity(''), alarmCountUnit)).toBe(added);
  const typed = addReportedInput(added, 'engineering.alarm', alarmQuantity('3'), alarmCountUnit);
  const ports = (JSON.parse(typed) as { dataRequirements: Record<string, unknown>[] }).dataRequirements;
  expect(ports.map((port) => port.quantity)).toEqual(['ActiveAlarmCount', 'ActiveAlarmCount:3']);
});

it('names a daily value apart from a current reading of the same field', () => {
  const blank = blankContractManifest('Both');
  const current = addCurrentInput(blank, {
    capabilityId: 'engineering.current',
    quantity: 'MotorAmps',
    unit: 'A',
  } as never);
  const both = addDailyInput(current, 'MotorAmps', 'A');
  const ports = (JSON.parse(both) as { dataRequirements: Record<string, unknown>[] }).dataRequirements;
  expect(ports.map(inputName)).toEqual(['MotorAmps', 'DailyMotorAmps']);
  expect(ports[1]).toMatchObject({ quantity: 'MotorAmps', alias: 'DailyMotorAmps' });
  // A field with no clash keeps its plain name.
  expect(addDailyInput(both, 'RunTime', 'h')).toContain('"quantity":"RunTime"');
  expect(
    inputName(
      (JSON.parse(addDailyInput(both, 'RunTime', 'h')) as { dataRequirements: Record<string, unknown>[] })
        .dataRequirements[2]!,
    ),
  ).toBe('RunTime');
});

it('offers no reading family as an option, since its quantity is only an example', () => {
  const options = sourceOptionsFrom([
    {
      adapterKey: 'cygnet',
      displayName: 'CygNet',
      operations: [
        operation('engineering.current', 'CasingPressure', null),
        { ...operation('engineering.current', 'PRCASXIN', null), quantityPattern: '[A-Za-z][A-Za-z0-9_]{0,31}' },
      ],
    },
  ] as never);
  expect(options.map((option) => option.quantity)).toEqual(['CasingPressure']);
});

it('keeps a name that is both a current reading and a daily value as two options', () => {
  const options = sourceOptionsFrom([
    {
      adapterKey: 'foresite',
      displayName: 'ForeSite',
      operations: [operation('engineering.current', 'THP', 'psia'), operation('engineering.daily', 'THP', 'psia')],
    },
  ] as never);
  expect(options.map((option) => [option.capabilityId, option.quantity, option.unit])).toEqual([
    ['engineering.current', 'THP', 'psia'],
    ['engineering.daily', 'THP', 'psia'],
  ]);
});

it('predicts the id the next input would be assigned, so a caller can tag it (for example with an external source) in one action', () => {
  const blank = blankContractManifest('Tagged');
  expect(peekNextInputId(blank)).toBe('input-1');
  const withOne = addCurrentInput(blank, { capabilityId: 'engineering.current', quantity: 'THP', unit: 'psia' } as never);
  expect(peekNextInputId(withOne)).toBe('input-2');
  // The prediction matches what the next add call actually assigns.
  const withTwo = addCurrentInput(withOne, { capabilityId: 'engineering.current', quantity: 'CHP', unit: 'psia' } as never);
  const ports = (JSON.parse(withTwo) as { dataRequirements: Record<string, unknown>[] }).dataRequirements;
  expect(ports[1]!.id).toBe('input-2');
});

it('builds and reads setpoint declarations by the rules the server uses', () => {
  expect(setpointFixture.fromParts.some((item) => item.quantity === null)).toBe(true);
  for (const item of setpointFixture.fromParts) {
    const ordinal = item.ordinal === null ? '' : String(item.ordinal);
    expect(setpointQuantity(item.group, ordinal, item.elementId), JSON.stringify(item)).toBe(item.quantity);
    if (item.quantity !== null)
      expect(parseSetpointQuantity(item.quantity)).toEqual({ group: item.group, ordinal, elementId: item.elementId });
  }
  for (const quantity of setpointFixture.unparseable) expect(parseSetpointQuantity(quantity), quantity).toBeNull();
  // The ordinal box holds text: a leading zero, a fraction or a number past the server's integer is refused too.
  for (const ordinal of ['01', '1.5', ' 1', '2147483648']) expect(setpointQuantity('A', ordinal, 'B'), ordinal).toBeNull();
  expect(setpointQuantity('A', '2147483647', 'B')).toBe('A#2147483647:B');
});

it('points a setpoint input at another place on the controller without renaming it', () => {
  const manifest = JSON.stringify({
    moduleId: 'authoring.d1',
    dataRequirements: [
      { id: 'in-1', quantity: 'SetPoints:HiLim', requiredCapability: 'engineering.setpoint', canonicalUnit: 'lb' },
      { id: 'in-2', quantity: 'SetPoints:LoLim', alias: 'Low', requiredCapability: 'engineering.setpoint', canonicalUnit: 'lb' },
      { id: 'in-3', quantity: 'PumpFillage', requiredCapability: 'engineering.current', canonicalUnit: '%' },
    ],
  });
  const ports = (json: string) => (JSON.parse(json) as { dataRequirements: Record<string, unknown>[] }).dataRequirements;

  // An input named by its quantity keeps that name as its alias, so its rules still read it.
  const unnamed = ports(setSetpointLocation(manifest, 'in-1', 'GLCtlParms#2:HiLim', ' klb '));
  expect(unnamed[0]).toMatchObject({ quantity: 'GLCtlParms#2:HiLim', canonicalUnit: 'klb', alias: 'SetPoints:HiLim' });
  expect(inputName(unnamed[0])).toBe('SetPoints:HiLim');
  expect(unnamed.slice(1)).toEqual(ports(manifest).slice(1));
  expect(ports(setSetpointLocation(manifest, 'in-2', 'GLCtlParms:LoLim', 'lb'))[1]).toMatchObject({
    quantity: 'GLCtlParms:LoLim',
    alias: 'Low',
  });

  // Nothing moves for half a setpoint, a blank unit, an input that is not a setpoint, an unknown input or no change.
  expect(setSetpointLocation(manifest, 'in-1', 'GLCtlParms:', 'lb')).toBe(manifest);
  expect(setSetpointLocation(manifest, 'in-1', 'GLCtlParms:HiLim', ' ')).toBe(manifest);
  expect(setSetpointLocation(manifest, 'in-3', 'GLCtlParms:HiLim', 'lb')).toBe(manifest);
  expect(setSetpointLocation(manifest, 'in-9', 'GLCtlParms:HiLim', 'lb')).toBe(manifest);
  expect(setSetpointLocation(manifest, 'in-1', 'SetPoints:HiLim', 'lb')).toBe(manifest);
  expect(setSetpointLocation('not json', 'in-1', 'GLCtlParms:HiLim', 'lb')).toBe('not json');
});
