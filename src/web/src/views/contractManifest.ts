import type { AdapterOperationsResponse } from '../api/generated/v1/types.gen';
import type { RulesRequestInput } from './rulesDiagnosticsApi';
import { historyWindow } from './rulesContract.generated';

/**
 * Edits for the portable typed contract of a module (roles are preserved, inputs are edited) as the same saved
 * manifest the server validates. Nothing here invents calculations, sample sources or provider fields.
 */
type Json = Record<string, unknown>;

// A quantity may be qualified by its group, as in UNICO:UMINSPM, or by a group and ordinal, as in a setpoint's
// "Group#Ordinal:Element" (see SetpointQuantity).
const identifier = /^[A-Za-z0-9][A-Za-z0-9._#-]{0,127}(:[A-Za-z0-9][A-Za-z0-9._-]{0,127})?$/;
// A controller setpoint's group and element names: a letter then letters, digits or underscores (see SetpointQuantity.IsIdentifier).
export const setpointNamePattern = /^[A-Za-z][A-Za-z0-9_]{0,63}$/;

// An ordinal is a whole number of 0 or more that fits the server's 32-bit integer (see SetpointQuantity.TryParse).
const ordinalPattern = /^(0|[1-9][0-9]{0,9})$/;
const isOrdinal = (ordinal: string) => ordinalPattern.test(ordinal) && Number(ordinal) <= 2147483647;

/**
 * Assembles a setpoint's wire-form quantity ("Group:Element" or "Group#Ordinal:Element"); see SetpointQuantity.TryFrom.
 * tests/fixtures/setpoint-quantities.json holds this and the server to the same rules.
 */
export function setpointQuantity(group: string, ordinal: string, elementId: string): string | null {
  if (!setpointNamePattern.test(group) || !setpointNamePattern.test(elementId)) return null;
  if (ordinal === '') return `${group}:${elementId}`;
  if (!isOrdinal(ordinal)) return null;
  return `${group}#${ordinal}:${elementId}`;
}

/** Where a setpoint is kept, as the parts an author types; the ordinal is '' when the group is not repeated. */
export type SetpointLocation = { group: string; ordinal: string; elementId: string };

/** Reads a setpoint's wire-form quantity back into its parts, or null when it is not one; see SetpointQuantity.TryParse. */
export function parseSetpointQuantity(quantity: string): SetpointLocation | null {
  const match = /^([^#:]*)(?:#([^#:]*))?:([^#:]*)$/.exec(quantity);
  if (!match) return null;
  const location = { group: match[1], ordinal: match[2] ?? '', elementId: match[3] };
  // Assembled again from the parts, so only the exact form the server reads comes back ("A#:B" and "A#01:B" do not).
  return setpointQuantity(location.group, location.ordinal, location.elementId) === quantity ? location : null;
}

// How many active alarms on the well: see ForeSiteAlarmContract.CountQuantity/CountUnit.
export const alarmCountQuantity = 'ActiveAlarmCount';
export const alarmCountUnit = 'count';

/** Assembles an alarm count's wire-form quantity ("ActiveAlarmCount" or "ActiveAlarmCount:{typeId}"); see ForeSiteAlarmContract.CountOfType. */
export function alarmQuantity(typeId: string): string | null {
  if (typeId === '') return alarmCountQuantity;
  if (!/^[1-9][0-9]{0,8}$/.test(typeId)) return null;
  return `${alarmCountQuantity}:${typeId}`;
}

// Scalar current readings are served under this registered capability; see AdapterOperationDescriptor.
export const scalarCurrentCapability = 'engineering.current';
/** A provider's own production-day field, read as the latest finished day; see AdapterReadRules. */
export const dailyCapability = 'engineering.daily';
/** The value of one field on a well's latest reported test; see AdapterReadRules. */
export const wellTestCapability = 'engineering.welltest';
/** The value of one field on the well's latest *valid* test, by ForeSite's own base validity rule; see AdapterReadRules. */
export const wellTestValidCapability = 'engineering.welltest-valid';
/** A controller setpoint's configured value; see AdapterReadRules. */
export const setpointCapability = 'engineering.setpoint';
export const alarmCapability = 'engineering.alarm';
/** A fact the provider records about the asset, such as its controller's device type, read as text. */
export const attributeCapability = 'asset.attribute';
// An enum input lists 1 to 32 different values of up to 64 characters (LogicModuleManifestValidator).
const maximumAttributeValues = 32;
const maximumAttributeValueLength = 64;
// eslint-disable-next-line no-control-regex
const controlCharacter = /[\u0000-\u001f\u007f]/;
const plainValue = (value: string) =>
  value !== '' && value.length <= maximumAttributeValueLength && !controlCharacter.test(value);
/** A window of one reading reduced to a number; see AdapterReadRules. */
export const historyCapability = 'engineering.history';
export const historyAggregations = ['last', 'min', 'max', 'average', 'sum', 'count'] as const;
export type HistoryAggregation = (typeof historyAggregations)[number];

/** A unit a history window may be given in (min or h), from the server's rules contract. */
export type WindowUnit = keyof typeof historyWindow.settingUnits;
export const windowUnits = Object.keys(historyWindow.settingUnits) as WindowUnit[];

/** A window as an author gives it: an amount in minutes or hours. */
export type WindowEntry = { amount: number; unit: WindowUnit };

/** The whole number of minutes in a window, or null when it is not whole minutes or is outside what the server reads. */
export function windowMinutes({ amount, unit }: WindowEntry): number | null {
  const minutes = amount * minutesPer(unit);
  return Number.isInteger(minutes) && minutes >= historyWindow.minimumMinutes && minutes <= historyWindow.maximumMinutes
    ? minutes
    : null;
}

/** The minutes in one of a window unit. */
export const minutesPer = (unit: WindowUnit): number => historyWindow.settingUnits[unit];

/** The whole amounts a window may be given as in a unit, for a number field's bounds. */
export function windowBounds(unit: WindowUnit): { min: number; max: number } {
  const factor = minutesPer(unit);
  return {
    min: Math.ceil(historyWindow.minimumMinutes / factor),
    max: Math.floor(historyWindow.maximumMinutes / factor),
  };
}

// A finished production day closes within a day and the record can post late, so two days is the default bound.
const dailyMaximumAgeSeconds = 172800;

/** A scalar current reading that at least one registered adapter operation declares it can serve. */
export type SourceOption = { quantity: string; capabilityId: string; unit: string | null; adapters: string[] };

/** An asset attribute an adapter declares, with the values it is known to take (suggestions only, never a limit). */
export type AttributeOption = { quantity: string; displayName: string; valueExamples: string[] };

/** The asset attributes the adapters declare, by name; examples from several adapters are merged. */
export function attributeOptionsFrom(adapters: readonly AdapterOperationsResponse[]): AttributeOption[] {
  const byQuantity = new Map<string, AttributeOption>();
  for (const adapter of adapters) {
    for (const operation of adapter.operations ?? []) {
      if (operation.capabilityId !== attributeCapability || !operation.quantity || operation.quantityPattern != null)
        continue;
      const examples = (operation.valueExamples ?? []).filter((value): value is string => typeof value === 'string');
      const existing = byQuantity.get(operation.quantity);
      if (existing) {
        for (const value of examples) if (!existing.valueExamples.includes(value)) existing.valueExamples.push(value);
        continue;
      }
      byQuantity.set(operation.quantity, {
        quantity: operation.quantity,
        displayName: operation.displayName || operation.quantity,
        valueExamples: [...examples],
      });
    }
  }
  return [...byQuantity.values()].sort((a, b) => a.quantity.localeCompare(b.quantity));
}

/** The values listed for an attribute input: 1 to 32 different plain values of up to 64 characters, or else null. */
function listedAttributeValues(values: readonly string[]): string[] | null {
  const listed = values.map((value) => value.trim());
  const sized = listed.length > 0 && listed.length <= maximumAttributeValues;
  return sized && new Set(listed).size === listed.length && listed.every(plainValue) ? listed : null;
}

/** The values an author typed for an attribute input, one per line or comma separated, in order and without repeats. */
export function attributeValuesFrom(text: string): string[] | null {
  return listedAttributeValues([
    ...new Set(
      text
        .split(/[,\n]/)
        .map((value) => value.trim())
        .filter((value) => value !== ''),
    ),
  ]);
}

/**
 * Adds an asset attribute (for example the controller's device type) as an enum input of the values the module handles.
 * It is text, so it has no unit and its schema is a string; the provider gives it no quality, so a module must accept
 * uncertain data. A value the provider reports that the module does not list fails the run, so a module never takes a
 * branch meant for another controller.
 */
export function addAttributeInput(manifestJson: string, quantity: string, values: readonly string[]): string {
  const manifest = parseManifest(manifestJson);
  const listed = listedAttributeValues(values);
  if (!manifest || !identifier.test(quantity) || !listed) return manifestJson;
  const ports = inputPorts(manifest);
  if (ports.some((port) => port.quantity === quantity && port.requiredCapability === attributeCapability))
    return manifestJson;
  const input = newInput(manifest, ports);
  const port: Json = {
    ...input,
    quantity,
    allowUncertainQuality: true,
    valueSchema: { schemaId: 'authoring.' + String(input.id) + '.string/v1', schema: { type: 'string' } },
    requiredCapability: attributeCapability,
    values: listed,
    ...aliasIfTaken(ports, quantity, 'Attribute'),
  };
  return JSON.stringify(withInputs(manifest, [...ports, port]));
}

/** Derived only from the Adapter Operations registry; nothing here is hardcoded per provider. */
export function sourceOptionsFrom(adapters: readonly AdapterOperationsResponse[]): SourceOption[] {
  const byQuantity = new Map<string, SourceOption & { unitConflict: boolean }>();
  for (const adapter of adapters) {
    const adapterName = adapter.displayName ?? adapter.adapterKey ?? '';
    for (const operation of adapter.operations ?? []) {
      if (
        operation.capability !== 'CurrentData' ||
        (operation.capabilityId !== scalarCurrentCapability &&
          operation.capabilityId !== dailyCapability &&
          operation.capabilityId !== wellTestCapability &&
          operation.capabilityId !== wellTestValidCapability &&
          operation.capabilityId !== alarmCapability) ||
        operation.structuredSchemaId != null ||
        // A family of readings (any point, any daily field) lists only an example; the author names the reading instead.
        operation.quantityPattern != null ||
        !operation.quantity
      )
        continue;
      const capabilityId = operation.capabilityId;
      // The same name can be both a current reading and a daily value, so the capability is part of the key.
      const key = `${capabilityId}|${operation.quantity}`;
      const unit = operation.unit ?? null;
      const existing = byQuantity.get(key);
      if (!existing) {
        byQuantity.set(key, {
          quantity: operation.quantity,
          capabilityId,
          unit,
          adapters: [adapterName],
          unitConflict: false,
        });
        continue;
      }
      if (!existing.adapters.includes(adapterName)) existing.adapters.push(adapterName);
      // Providers that disagree on a unit never get a silently chosen one.
      if (existing.unit !== unit) existing.unitConflict = true;
    }
  }
  return [...byQuantity.values()]
    .map(({ unitConflict, ...option }) => (unitConflict ? { ...option, unit: null } : option))
    .sort((a, b) => a.quantity.localeCompare(b.quantity));
}

function isObject(value: unknown): value is Json {
  return Boolean(value) && typeof value === 'object' && !Array.isArray(value);
}

export function parseManifest(source: string | null | undefined): Json | null {
  if (!source) return null;
  try {
    const value: unknown = JSON.parse(source);
    return isObject(value) ? value : null;
  } catch {
    return null;
  }
}

function inputPorts(manifest: Json): Json[] {
  const list = manifest.dataRequirements;
  return Array.isArray(list) ? list.filter(isObject) : [];
}

export function inputsOf(manifestJson: string): Record<string, unknown>[] {
  const manifest = parseManifest(manifestJson);
  return manifest ? inputPorts(manifest) : [];
}

/** The id the next add*Input call on this manifest would assign, so a caller can tag that input (for example with
 * an external source) in the same action that adds it, without waiting for a render round-trip. */
export function peekNextInputId(manifestJson: string): string {
  const manifest = parseManifest(manifestJson);
  return nextId(manifest ? inputPorts(manifest) : []);
}

function scalarSchema(id: string) {
  return { schemaId: 'authoring.' + id + '.number/v1', schema: { type: 'number' } };
}

/** A blank, valid-to-save contract: one neutral asset role and no ports yet. */
export function blankContractManifest(name: string, adapterKey?: string): string {
  return JSON.stringify({
    ...(adapterKey ? { requiredAdapterKey: adapterKey } : {}),
    manifestVersion: 2,
    moduleId: 'authoring.' + crypto.randomUUID(),
    version: '1.0.0',
    displayName: name,
    publisher: 'WellSite AutoPilot',
    runtime: 'DotNet',
    executionProfile: 'ScheduledOneShot',
    entryPoint: 'contract.unset',
    minimumSdkVersion: '1.2.0',
    assetRequirements: [{ role: 'asset', minimumCount: 1, maximumCount: 1, requiredTraits: [] }],
    dataRequirements: [],
    commandRequirements: [],
    outputRequirements: [],
  });
}

/** True when every port has a quantity the server will accept; the server remains the authority. */
export function contractIsComplete(source: string | null | undefined): boolean {
  const manifest = parseManifest(source);
  if (!manifest) return false;
  const outputs = Array.isArray(manifest.outputRequirements) ? manifest.outputRequirements.filter(isObject) : [];
  return (
    inputPorts(manifest).every(
      (port) =>
        typeof port.quantity === 'string' &&
        identifier.test(port.quantity) &&
        typeof port.requiredCapability === 'string' &&
        identifier.test(port.requiredCapability),
    ) && outputs.every((port) => typeof port.quantity === 'string' && identifier.test(port.quantity))
  );
}

function withInputs(manifest: Json, ports: Json[]): Json {
  return { ...manifest, dataRequirements: ports };
}

function nextId(ports: Json[]): string {
  const used = new Set(ports.map((port) => port.id));
  let n = ports.length + 1;
  while (used.has('input-' + n)) n += 1;
  return 'input-' + n;
}

function newInput(manifest: Json, ports: Json[]): Json {
  const id = nextId(ports);
  const roles = Array.isArray(manifest.assetRequirements) ? manifest.assetRequirements.filter(isObject) : [];
  return {
    id,
    assetRole: typeof roles[0]?.role === 'string' ? roles[0].role : 'asset',
    quantity: '',
    access: 'Current',
    canonicalUnit: null,
    maximumAgeSeconds: null,
    allowUncertainQuality: false,
    valueSchema: scalarSchema(id),
    // Chosen by picking a registered quantity; a free-text capability would never match an adapter.
    requiredCapability: '',
  };
}

/** The name a module's expressions use for an input: its alias when it has one, otherwise the quantity. */
export function inputName(port: Record<string, unknown>): string {
  return typeof port.alias === 'string' && port.alias !== '' ? port.alias : String(port.quantity ?? '');
}

/** An alias only when the quantity alone would clash with another input, for example a current and a daily reading of one field. */
function aliasIfTaken(ports: Json[], quantity: string, prefix: string): Json {
  return ports.some((port) => inputName(port) === quantity) ? { alias: prefix + quantity } : {};
}

/** Adds a registered current reading as an input, with its registered unit and capability already filled in. */
export function addCurrentInput(manifestJson: string, option: SourceOption): string {
  const manifest = parseManifest(manifestJson);
  if (!manifest || !identifier.test(option.quantity)) return manifestJson;
  const ports = inputPorts(manifest);
  if (ports.some((port) => port.quantity === option.quantity && port.requiredCapability === option.capabilityId))
    return manifestJson;
  const port = {
    ...newInput(manifest, ports),
    quantity: option.quantity,
    requiredCapability: option.capabilityId,
    ...aliasIfTaken(ports, option.quantity, 'Current'),
  };
  return JSON.stringify(withInputs(manifest, [...ports, option.unit ? { ...port, canonicalUnit: option.unit } : port]));
}

/** Removes the input with this id. */
export function removeInput(manifestJson: string, inputId: string): string {
  const manifest = parseManifest(manifestJson);
  if (!manifest) return manifestJson;
  return JSON.stringify(
    withInputs(
      manifest,
      inputPorts(manifest).filter((port) => port.id !== inputId),
    ),
  );
}

/** The inputs, by the name expressions use, whose history window length is read from this setting. */
export function inputsWindowedBy(manifestJson: string, setting: string): string[] {
  return inputsOf(manifestJson)
    .filter((port) => port.windowMinutesFrom === setting)
    .map(inputName);
}

/** Points every history window read from one setting at the setting's new name; unchanged text when none reads it. */
export function renameWindowSetting(manifestJson: string, from: string, to: string): string {
  const manifest = parseManifest(manifestJson);
  if (!manifest || !inputPorts(manifest).some((port) => port.windowMinutesFrom === from)) return manifestJson;
  return JSON.stringify(
    withInputs(
      manifest,
      inputPorts(manifest).map((port) => (port.windowMinutesFrom === from ? { ...port, windowMinutesFrom: to } : port)),
    ),
  );
}

/** Changes the maximum age, in seconds, of one input; null means no limit. */
export function setInputMaximumAge(manifestJson: string, inputId: string, seconds: number | null): string {
  const manifest = parseManifest(manifestJson);
  if (!manifest) return manifestJson;
  return JSON.stringify(
    withInputs(
      manifest,
      inputPorts(manifest).map((port) => (port.id === inputId ? { ...port, maximumAgeSeconds: seconds } : port)),
    ),
  );
}

/**
 * Points a setpoint input at another place on the controller: a new group, ordinal or element, and the unit it is kept in.
 * The input keeps the name its rules use (an input named by its quantity gets that name as its alias), so nothing that reads
 * it changes. Unchanged text when the input is not a setpoint, the quantity is not one, the unit is blank or nothing moved.
 */
export function setSetpointLocation(manifestJson: string, inputId: string, quantity: string, unit: string): string {
  const manifest = parseManifest(manifestJson);
  const trimmed = unit.trim();
  if (!manifest || !trimmed || !parseSetpointQuantity(quantity)) return manifestJson;
  const ports = inputPorts(manifest);
  const target = ports.find((port) => port.id === inputId && port.requiredCapability === setpointCapability);
  if (!target || (target.quantity === quantity && target.canonicalUnit === trimmed)) return manifestJson;
  return JSON.stringify(
    withInputs(
      manifest,
      ports.map((port) =>
        port === target ? { ...port, quantity, canonicalUnit: trimmed, alias: inputName(port) } : port,
      ),
    ),
  );
}

/** An input is required unless its port says otherwise; only the optional state is stored. */
export const inputIsOptional = (port: Record<string, unknown>) => port.required === false;

/** Makes one input optional, so a run goes on without it, or required again. */
export function setInputOptional(manifestJson: string, inputId: string, optional: boolean): string {
  const manifest = parseManifest(manifestJson);
  if (!manifest) return manifestJson;
  return JSON.stringify(
    withInputs(
      manifest,
      inputPorts(manifest).map((port) => {
        if (port.id !== inputId) return port;
        const rest = { ...port };
        delete rest.required;
        return optional ? { ...rest, required: false } : rest;
      }),
    ),
  );
}

/** What the rules diagnostics need to know of an input: its name and unit, and whether it is optional or one of a list. */
export function rulesInputOf(port: Record<string, unknown>): RulesRequestInput {
  const values = Array.isArray(port.values)
    ? port.values.filter((value): value is string => typeof value === 'string')
    : null;
  return {
    name: inputName(port),
    unit: typeof port.canonicalUnit === 'string' && port.canonicalUnit !== '' ? port.canonicalUnit : null,
    ...(values ? { kind: 'enum' as const, values } : {}),
    ...(inputIsOptional(port) ? { required: false as const } : {}),
  };
}

/**
 * Adds a window of a registered reading, reduced to one number, as an input. The window is given in minutes or hours and
 * saved in minutes; the input's name says it the way it was given (PumpFillageAverage6h). The same reading, window and
 * reduction is added once.
 */
export function addHistoryInput(
  manifestJson: string,
  option: SourceOption,
  window: WindowEntry,
  aggregation: HistoryAggregation,
): string {
  const manifest = parseManifest(manifestJson);
  const minutes = windowMinutes(window);
  if (!manifest || !identifier.test(option.quantity) || minutes === null) return manifestJson;
  const ports = inputPorts(manifest);
  if (
    ports.some(
      (port) =>
        port.quantity === option.quantity &&
        port.requiredCapability === historyCapability &&
        port.windowMinutes === minutes &&
        port.aggregation === aggregation,
    )
  )
    return manifestJson;
  const windowName = window.amount + (window.unit === 'h' ? 'h' : 'm');
  const port: Json = {
    ...newInput(manifest, ports),
    quantity: option.quantity,
    canonicalUnit: option.unit,
    access: 'History',
    // Trend samples carry no verified quality, so a module reading them must accept uncertain data.
    allowUncertainQuality: true,
    requiredCapability: historyCapability,
    windowMinutes: minutes,
    aggregation,
    alias: option.quantity + aggregation[0].toUpperCase() + aggregation.slice(1) + windowName,
  };
  return JSON.stringify(withInputs(manifest, [...ports, port]));
}

/**
 * Adds a well test field, a controller setpoint, or an alarm count as an input. A setpoint always states its unit.
 * A well test field's unit is null: ForeSite's well-test unit is read live, not from this adapter's static catalogue (see
 * docs/architecture/foresite-adapter.md, "Well test and setpoint reads"), and the author is trusted to assume the
 * connection's provider reports well test values in the expected unit system, so no canonicalUnit is pinned and
 * no unit check runs at execution (LogicModuleInputValidation only checks a non-null CanonicalUnit). An alarm count
 * always states its unit too (ForeSiteAlarmContract.CountUnit, "count").
 */
export function addReportedInput(
  manifestJson: string,
  capability:
    typeof wellTestCapability | typeof wellTestValidCapability | typeof setpointCapability | typeof alarmCapability,
  quantity: string,
  unit: string | null,
): string {
  const manifest = parseManifest(manifestJson);
  if (!manifest || !identifier.test(quantity) || (capability === setpointCapability && !unit?.trim()))
    return manifestJson;
  const ports = inputPorts(manifest);
  if (ports.some((port) => port.quantity === quantity && port.requiredCapability === capability)) return manifestJson;
  const port: Json = {
    ...newInput(manifest, ports),
    quantity,
    canonicalUnit: unit?.trim() || null,
    // These records carry no verified quality, so a module reading them must accept uncertain data.
    allowUncertainQuality: true,
    requiredCapability: capability,
    ...aliasIfTaken(
      ports,
      quantity,
      capability === setpointCapability
        ? 'Setpoint'
        : capability === alarmCapability
          ? 'Alarm'
          : capability === wellTestValidCapability
            ? 'WellTestValid'
            : 'WellTest',
    ),
  };
  return JSON.stringify(withInputs(manifest, [...ports, port]));
}

/** Adds a discovered provider daily field as an input. A field already declared as a daily input is left alone. */
export function addDailyInput(manifestJson: string, quantity: string, unit: string | null): string {
  const manifest = parseManifest(manifestJson);
  if (!manifest || !identifier.test(quantity)) return manifestJson;
  const ports = inputPorts(manifest);
  if (ports.some((port) => port.quantity === quantity && port.requiredCapability === dailyCapability))
    return manifestJson;
  const port: Json = {
    ...newInput(manifest, ports),
    quantity,
    canonicalUnit: unit,
    maximumAgeSeconds: dailyMaximumAgeSeconds,
    // The daily record carries no verified quality, so a module reading it must accept uncertain data.
    allowUncertainQuality: true,
    requiredCapability: dailyCapability,
    ...aliasIfTaken(ports, quantity, 'Daily'),
  };
  return JSON.stringify(withInputs(manifest, [...ports, port]));
}
