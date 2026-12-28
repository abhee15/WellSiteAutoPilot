import { useEffect, useMemo, useState } from 'react';
import type { GuidedProviderResponse, GuidedSourceHintRequest } from '../api/generated/v1/types.gen';
import { ActionButton } from '../components/ActionButton';
import { NumberField, SelectField, TextAreaField, TextField } from '../components/FormFields';
import { Notice } from '../components/Notice';
import { Section } from '../components/Section';
import { t } from '../localization';
import type { MessageKey } from '../localization';
import { loadAdapterOperations } from './adapterOperations';
import { InputCard, aggregationLabels, sourceLabels, text } from './AuthoringInputCard';
import {
  addAttributeInput,
  addCurrentInput,
  addDailyInput,
  addHistoryInput,
  addReportedInput,
  inputName,
  dailyCapability,
  historyAggregations,
  setpointCapability,
  setpointQuantity,
  alarmCapability,
  alarmCountUnit,
  alarmQuantity,
  attributeCapability,
  attributeOptionsFrom,
  attributeValuesFrom,
  wellTestCapability,
  wellTestValidCapability,
  inputsOf,
  minutesPer,
  peekNextInputId,
  sourceOptionsFrom,
  windowBounds,
  windowMinutes,
  windowUnits,
} from './contractManifest';
import type { AttributeOption, HistoryAggregation, SourceOption, WindowUnit } from './contractManifest';
import { classGuidanceFrom, implausibleForClass, namedReadingMatcher } from './adapterGuidance';
import type { AssetClassGuidance } from './adapterGuidance';

// Where a reading can come from. Each kind is added here once its readings can be listed and run; alarm counts, asset
// attributes and external sources are added below only when the provider offers them.
const inputSources = ['current', 'daily', 'wellTest', 'wellTestValid', 'setpoint', 'history'] as const;
const otherField = '__other';
// A point on an external source, as the server accepts it (see AdapterReadRules.IsPointName). A point read from the draft's own
// adapter is checked against that adapter's own whole-name pattern instead (see namedReadingMatcher).
const externalPointPattern = /^[A-Za-z][A-Za-z0-9_]{0,31}$/;

/** The provider's own point name and an optional unit, with the registered readings offered as suggestions only. */
function PointFields({
  name,
  unit,
  suggestions,
  onName,
  onUnit,
}: {
  name: string;
  unit: string;
  suggestions: readonly SourceOption[];
  onName: (name: string) => void;
  onUnit: (unit: string) => void;
}) {
  return (
    <>
      <TextField
        label={t('flow.pointName')}
        helper={t('flow.pointNameHelp')}
        list="flow-point-suggestions"
        value={name}
        maxLength={32}
        onChange={(event) => onName(event.target.value.trim())}
      />
      <datalist id="flow-point-suggestions">
        {suggestions.map((option) => (
          <option key={option.quantity} value={option.quantity} />
        ))}
      </datalist>
      <TextField
        label={t('flow.dailyUnit')}
        helper={t('flow.pointUnitHelp')}
        value={unit}
        maxLength={32}
        onChange={(event) => onUnit(event.target.value)}
      />
    </>
  );
}

/** A controller setpoint, typed directly: there is no catalogue to pick from, so the module author names the data
 * group, an optional ordinal distinguishing repeated groups, the element within it, and the unit it is stored in. */
function SetpointFields({
  group,
  ordinal,
  elementId,
  unit,
  onGroup,
  onOrdinal,
  onElement,
  onUnit,
}: {
  group: string;
  ordinal: string;
  elementId: string;
  unit: string;
  onGroup: (group: string) => void;
  onOrdinal: (ordinal: string) => void;
  onElement: (elementId: string) => void;
  onUnit: (unit: string) => void;
}) {
  return (
    <>
      <TextField
        label={t('flow.setpointGroup')}
        helper={t('flow.setpointGroupHelp')}
        value={group}
        maxLength={64}
        onChange={(event) => onGroup(event.target.value.trim())}
      />
      <NumberField
        label={t('flow.setpointOrdinal')}
        optional
        helper={t('flow.setpointOrdinalHelp')}
        min={0}
        step={1}
        value={ordinal}
        onChange={(event) => onOrdinal(event.target.value)}
      />
      <TextField
        label={t('flow.setpointElement')}
        helper={t('flow.setpointElementHelp')}
        value={elementId}
        maxLength={64}
        onChange={(event) => onElement(event.target.value.trim())}
      />
      <TextField
        label={t('flow.dailyUnit')}
        helper={t('flow.setpointUnitHelp')}
        value={unit}
        maxLength={64}
        onChange={(event) => onUnit(event.target.value)}
      />
    </>
  );
}
const defaultWindowMinutes = 60;
const windowUnitLabels = { min: 'flow.windowUnitMinutes', h: 'flow.windowUnitHours' } as const satisfies Record<
  WindowUnit,
  MessageKey
>;

/**
 * Adds one input: the source it is read from (a reading of the draft's own adapter, a daily value, a well test, a setpoint,
 * an alarm count, a window over history, or an external source) and what to read there. What is offered comes from the
 * draft's adapter, so a provider that serves other readings offers other choices. Shared by the Workflow inputs list and
 * the Flow tab's add control.
 */
export function AddInput({
  providerKey,
  externalSources,
  manifest,
  onEdit,
  onHint,
}: {
  providerKey: string;
  externalSources: NonNullable<GuidedProviderResponse['externalSources']>;
  manifest: string;
  onEdit: (next: string) => void;
  onHint: (inputId: string, next: GuidedSourceHintRequest | null) => void;
}) {
  const [options, setOptions] = useState<SourceOption[] | null>(null);
  const [namedPoints, setNamedPoints] = useState(false);
  const [classGuidance, setClassGuidance] = useState<AssetClassGuidance[]>([]);
  // The class the author expects, per classified asset type of the draft's adapter (resource kind to class key).
  const [expectedClass, setExpectedClass] = useState<Record<string, string>>({});
  const [isNamedReading, setIsNamedReading] = useState<(name: string) => boolean>(() => () => false);
  const [setpoints, setSetpoints] = useState(false);
  const [alarmCounts, setAlarmCounts] = useState(false);
  const [attributes, setAttributes] = useState<AttributeOption[]>([]);
  const [attributeQuantity, setAttributeQuantity] = useState('');
  const [attributeValues, setAttributeValues] = useState('');
  const [externalSourceKey, setExternalSourceKey] = useState('');
  const [pointName, setPointName] = useState('');
  const [pointUnit, setPointUnit] = useState('');
  const [sourceKind, setSourceKind] = useState('');
  const [dailyField, setDailyField] = useState('');
  const [dailyUnit, setDailyUnit] = useState('');
  const [dailyChoice, setDailyChoice] = useState('');
  const [reportedQuantity, setReportedQuantity] = useState('');
  const [setpointGroup, setSetpointGroup] = useState('');
  const [setpointOrdinal, setSetpointOrdinal] = useState('');
  const [setpointElement, setSetpointElement] = useState('');
  const [setpointUnit, setSetpointUnit] = useState('');
  const [alarmTypeId, setAlarmTypeId] = useState('');
  const [historyQuantity, setHistoryQuantity] = useState('');
  const [historyWindow, setHistoryWindow] = useState(String(defaultWindowMinutes));
  const [historyWindowUnit, setHistoryWindowUnit] = useState<WindowUnit>('min');
  const [historyAggregation, setHistoryAggregation] = useState<HistoryAggregation>('average');
  const inputs = useMemo(() => inputsOf(manifest), [manifest]);
  // "External source", "Active alarms" and "Asset attribute" are only meaningful choices when the provider offers them
  // (see GuidedProviderCatalogue, AdapterReadRules.ServesAlarmCounts and AdapterReadRules.ServesAttribute).
  const availableSources = useMemo(() => {
    const kinds: (typeof inputSources)[number][] = [...inputSources];
    const withAlarm = alarmCounts ? [...kinds, 'alarm' as const] : kinds;
    const withAttribute = attributes.length > 0 ? [...withAlarm, 'attribute' as const] : withAlarm;
    return externalSources.length > 0 ? [...withAttribute, 'external' as const] : withAttribute;
  }, [externalSources, alarmCounts, attributes]);
  // Advisory only (P222/P226): no asset exists yet, so this is what the draft's adapter publishes, never a live check.
  const chosenClasses = classGuidance.flatMap((type) => {
    const key = expectedClass[type.resourceKind];
    const chosen = key ? type.classes.find((item) => item.key === key) : undefined;
    return chosen ? [{ type, chosen }] : [];
  });
  const implausibleFor = (option: SourceOption) =>
    chosenClasses.find(({ type, chosen }) =>
      implausibleForClass(type, chosen.key, option.capabilityId, option.quantity),
    )?.chosen;
  // A window can be read from any reading the provider serves as a current value, so no list of its own is kept.
  const offeredHistory = (options ?? []).filter((option) => option.capabilityId === 'engineering.current');
  const offeredFor = (capabilityId: string) =>
    (options ?? []).filter(
      (option) =>
        option.capabilityId === capabilityId &&
        !inputs.some(
          (input) =>
            input.quantity === option.quantity &&
            (input.requiredCapability === dailyCapability) === (capabilityId === dailyCapability),
        ),
    );
  const offered = offeredFor('engineering.current');
  // A suggestion fills its unit; typing past it drops that filled unit again, while a unit the author typed stays.
  const changePointName = (name: string) => {
    const known = offeredHistory.find((item) => item.quantity === name);
    const previous = offeredHistory.find((item) => item.quantity === pointName);
    if (known) setPointUnit(known.unit ?? '');
    else if (previous && pointUnit === (previous.unit ?? '')) setPointUnit('');
    setPointName(name);
  };
  const offeredDaily = offeredFor(dailyCapability);
  // Setpoints have no catalogue to offer or check against pre-authoring: the author names the group, ordinal and
  // element directly (see SetpointQuantity), and whether that group/element exists on a real controller is found
  // only at configuration time, once a real asset's data groups are read.
  const reportedCapability = sourceKind === 'wellTestValid' ? wellTestValidCapability : wellTestCapability;
  const offeredReported = (options ?? []).filter(
    (option) =>
      option.capabilityId === reportedCapability &&
      !inputs.some((input) => input.quantity === option.quantity && input.requiredCapability === reportedCapability),
  );
  const enteredSetpointQuantity = setpointQuantity(setpointGroup, setpointOrdinal, setpointElement);
  const enteredAlarmQuantity = alarmQuantity(alarmTypeId.trim());
  const attributeInputs = inputs.filter((input) => input.requiredCapability === attributeCapability);
  const takenAttributes = new Set(attributeInputs.map((input) => input.quantity));
  const offeredAttributes = attributes.filter((option) => !takenAttributes.has(option.quantity));
  const chosenAttribute = offeredAttributes.find((option) => option.quantity === attributeQuantity);
  const enteredAttributeValues = attributeValuesFrom(attributeValues);
  const noReadings = options !== null && options.length === 0 && !namedPoints;
  const nothingOffered = noReadings && !setpoints && !alarmCounts && attributes.length === 0;
  const optionLabel = (option: SourceOption) => {
    const implausible = implausibleFor(option);
    return (
      (option.unit ? option.quantity + ' (' + option.unit + ')' : option.quantity) +
      (implausible ? ' ' + t('flow.readingClassImplausibleShort', { className: implausible.displayName }) : '')
    );
  };

  useEffect(() => {
    const controller = new AbortController();
    void loadAdapterOperations(controller.signal)
      .then((adapters) => {
        if (controller.signal.aborted) return;
        const own = adapters.filter((adapter) => adapter.adapterKey?.toLowerCase() === providerKey.toLowerCase());
        setNamedPoints(own.some((adapter) => adapter.servesNamedPoints));
        setSetpoints(own.some((adapter) => adapter.servesSetpoints));
        setAlarmCounts(own.some((adapter) => adapter.servesAlarmCounts));
        setAttributes(attributeOptionsFrom(own));
        setOptions(sourceOptionsFrom(own));
        setClassGuidance(classGuidanceFrom(own));
        const matcher = namedReadingMatcher(own, 'engineering.current');
        setIsNamedReading(() => matcher ?? (() => false));
      })
      .catch(() => {
        if (controller.signal.aborted) return;
        setOptions([]);
        setClassGuidance([]);
      });
    return () => controller.abort();
  }, [providerKey]);

  return (
    <>
      {nothingOffered ? (
        <Notice tone="info" announce={false}>
          {t('flow.noInputsOffered')}
        </Notice>
      ) : (
        <div className="authoring-add">
          <SelectField
            label={t('flow.inputSource')}
            value={sourceKind}
            disabled={options === null}
            onChange={(event) => {
              setSourceKind(event.target.value);
              setPointName('');
              setPointUnit('');
              setSetpointGroup('');
              setSetpointOrdinal('');
              setSetpointElement('');
              setSetpointUnit('');
              setAlarmTypeId('');
              setAttributeQuantity('');
              setAttributeValues('');
              setExternalSourceKey('');
            }}
          >
            <option value="">{t('flow.chooseSource')}</option>
            {availableSources.map((kind) => (
              <option key={kind} value={kind}>
                {t(sourceLabels[kind])}
              </option>
            ))}
          </SelectField>
          {(sourceKind === 'current' || sourceKind === 'daily' || sourceKind === 'history') &&
            classGuidance.map((type) => (
              <SelectField
                key={type.resourceKind}
                label={type.label}
                optional
                helper={t('flow.expectedClassHelp')}
                value={expectedClass[type.resourceKind] ?? ''}
                onChange={(event) => setExpectedClass({ ...expectedClass, [type.resourceKind]: event.target.value })}
              >
                <option value="">{t('flow.anyClass')}</option>
                {type.classes.map((item) => (
                  <option key={item.key} value={item.key}>
                    {item.displayName}
                  </option>
                ))}
              </SelectField>
            ))}
          {sourceKind === 'current' && namedPoints && (
            <form
              className="authoring-flow-search authoring-flow-point"
              onSubmit={(event) => {
                event.preventDefault();
                if (!isNamedReading(pointName)) return;
                onEdit(
                  addCurrentInput(manifest, {
                    quantity: pointName,
                    capabilityId: 'engineering.current',
                    unit: pointUnit.trim() || null,
                    adapters: [],
                  }),
                );
                setPointName('');
                setPointUnit('');
                setSourceKind('');
              }}
            >
              <PointFields
                name={pointName}
                unit={pointUnit}
                suggestions={offeredHistory}
                onName={changePointName}
                onUnit={setPointUnit}
              />
              <ActionButton type="submit" label={t('flow.add')} disabled={!isNamedReading(pointName)} />
            </form>
          )}
          {sourceKind === 'current' && !namedPoints && (
            <SelectField
              label={t('flow.addInput')}
              helper={t('flow.addInputHelp')}
              value=""
              disabled={offered.length === 0}
              onChange={(event) => {
                const option = offered.find((item) => item.quantity === event.target.value);
                if (option) {
                  onEdit(addCurrentInput(manifest, option));
                  setSourceKind('');
                }
              }}
            >
              <option value="">{t('flow.chooseInput')}</option>
              {offered.map((option) => (
                <option key={option.quantity} value={option.quantity}>
                  {optionLabel(option)}
                </option>
              ))}
            </SelectField>
          )}
          {sourceKind === 'daily' && (
            <SelectField
              label={t('flow.addDailyInput')}
              value={dailyChoice}
              onChange={(event) => {
                const choice = event.target.value;
                const option = offeredDaily.find((item) => item.quantity === choice);
                if (option) {
                  onEdit(addDailyInput(manifest, option.quantity, option.unit));
                  setDailyChoice('');
                  setSourceKind('');
                } else setDailyChoice(choice);
              }}
            >
              <option value="">{t('flow.chooseInput')}</option>
              {offeredDaily.map((option) => (
                <option key={option.quantity} value={option.quantity}>
                  {optionLabel(option)}
                </option>
              ))}
              <option value={otherField}>{t('flow.otherField')}</option>
            </SelectField>
          )}
          {(sourceKind === 'wellTest' || sourceKind === 'wellTestValid') && (
            <form
              className="authoring-flow-reported"
              onSubmit={(event) => {
                event.preventDefault();
                if (!reportedQuantity) return;
                // No unit is pinned here: the connection's provider is trusted to report well test values in the
                // expected unit system, so no unit check runs at execution. See contractManifest.ts addReportedInput.
                onEdit(addReportedInput(manifest, reportedCapability, reportedQuantity, null));
                setReportedQuantity('');
                setSourceKind('');
              }}
            >
              <SelectField
                label={t(sourceKind === 'wellTestValid' ? 'flow.wellTestValidReading' : 'flow.wellTestReading')}
                value={reportedQuantity}
                onChange={(event) => setReportedQuantity(event.target.value)}
              >
                <option value="">{t('flow.chooseInput')}</option>
                {offeredReported.map((option) => (
                  <option key={option.quantity} value={option.quantity}>
                    {option.quantity}
                  </option>
                ))}
              </SelectField>
              <ActionButton type="submit" label={t('flow.add')} disabled={!reportedQuantity} />
            </form>
          )}
          {sourceKind === 'setpoint' && (
            <form
              className="authoring-flow-setpoint"
              onSubmit={(event) => {
                event.preventDefault();
                if (!enteredSetpointQuantity || !setpointUnit.trim()) return;
                onEdit(addReportedInput(manifest, setpointCapability, enteredSetpointQuantity, setpointUnit));
                setSetpointGroup('');
                setSetpointOrdinal('');
                setSetpointElement('');
                setSetpointUnit('');
                setSourceKind('');
              }}
            >
              <SetpointFields
                group={setpointGroup}
                ordinal={setpointOrdinal}
                elementId={setpointElement}
                unit={setpointUnit}
                onGroup={setSetpointGroup}
                onOrdinal={setSetpointOrdinal}
                onElement={setSetpointElement}
                onUnit={setSetpointUnit}
              />
              <ActionButton
                type="submit"
                label={t('flow.add')}
                disabled={!enteredSetpointQuantity || !setpointUnit.trim()}
              />
            </form>
          )}
          {sourceKind === 'alarm' && (
            <form
              className="authoring-flow-reported"
              onSubmit={(event) => {
                event.preventDefault();
                if (!enteredAlarmQuantity) return;
                onEdit(addReportedInput(manifest, alarmCapability, enteredAlarmQuantity, alarmCountUnit));
                setAlarmTypeId('');
                setSourceKind('');
              }}
            >
              <NumberField
                label={t('flow.alarmTypeId')}
                optional
                helper={t('flow.alarmTypeIdHelp')}
                min={1}
                step={1}
                value={alarmTypeId}
                onChange={(event) => setAlarmTypeId(event.target.value)}
              />
              <ActionButton type="submit" label={t('flow.add')} disabled={!enteredAlarmQuantity} />
            </form>
          )}
          {sourceKind === 'attribute' && (
            <form
              className="authoring-flow-reported"
              onSubmit={(event) => {
                event.preventDefault();
                if (!chosenAttribute || !enteredAttributeValues) return;
                onEdit(addAttributeInput(manifest, chosenAttribute.quantity, enteredAttributeValues));
                setAttributeQuantity('');
                setAttributeValues('');
                setSourceKind('');
              }}
            >
              <SelectField
                label={t('flow.attributeReading')}
                value={attributeQuantity}
                onChange={(event) => setAttributeQuantity(event.target.value)}
              >
                <option value="">{t('flow.chooseInput')}</option>
                {offeredAttributes.map((option) => (
                  <option key={option.quantity} value={option.quantity}>
                    {option.displayName}
                  </option>
                ))}
              </SelectField>
              <TextAreaField
                label={t('flow.attributeValues')}
                helper={
                  chosenAttribute && chosenAttribute.valueExamples.length > 0
                    ? t('flow.attributeValuesHelpExamples', { values: chosenAttribute.valueExamples.join(', ') })
                    : t('flow.attributeValuesHelp')
                }
                value={attributeValues}
                rows={3}
                maxLength={2400}
                onChange={(event) => setAttributeValues(event.target.value)}
              />
              <ActionButton
                type="submit"
                label={t('flow.add')}
                disabled={!chosenAttribute || !enteredAttributeValues}
              />
            </form>
          )}
          {sourceKind === 'history' && (
            <form
              className="authoring-flow-search authoring-flow-point"
              onSubmit={(event) => {
                event.preventDefault();
                const option = namedPoints
                  ? isNamedReading(pointName)
                    ? {
                        quantity: pointName,
                        capabilityId: 'engineering.current',
                        unit: pointUnit.trim() || null,
                        adapters: [],
                      }
                    : undefined
                  : offeredHistory.find((item) => item.quantity === historyQuantity);
                const window = { amount: Number(historyWindow), unit: historyWindowUnit };
                if (!option || windowMinutes(window) === null) return;
                onEdit(addHistoryInput(manifest, option, window, historyAggregation));
                setHistoryQuantity('');
                setPointName('');
                setPointUnit('');
                setSourceKind('');
              }}
            >
              {namedPoints ? (
                <PointFields
                  name={pointName}
                  unit={pointUnit}
                  suggestions={offeredHistory}
                  onName={changePointName}
                  onUnit={setPointUnit}
                />
              ) : (
                <SelectField
                  label={t('flow.historyReading')}
                  value={historyQuantity}
                  onChange={(event) => setHistoryQuantity(event.target.value)}
                >
                  <option value="">{t('flow.chooseInput')}</option>
                  {offeredHistory.map((option) => (
                    <option key={option.quantity} value={option.quantity}>
                      {optionLabel(option)}
                    </option>
                  ))}
                </SelectField>
              )}
              <NumberField
                label={t('flow.historyWindow')}
                {...windowBounds(historyWindowUnit)}
                step={1}
                value={historyWindow}
                onChange={(event) => setHistoryWindow(event.target.value)}
              />
              <SelectField
                label={t('flow.historyWindowUnit')}
                value={historyWindowUnit}
                onChange={(event) => {
                  const unit = event.target.value as WindowUnit;
                  // Keep the same window when it can be given in the new unit, so 60 minutes becomes 1 hour.
                  const minutes = windowMinutes({ amount: Number(historyWindow), unit: historyWindowUnit });
                  if (minutes !== null && Number.isInteger(minutes / minutesPer(unit)))
                    setHistoryWindow(String(minutes / minutesPer(unit)));
                  setHistoryWindowUnit(unit);
                }}
              >
                {windowUnits.map((unit) => (
                  <option key={unit} value={unit}>
                    {t(windowUnitLabels[unit])}
                  </option>
                ))}
              </SelectField>
              <SelectField
                label={t('flow.historyAggregation')}
                value={historyAggregation}
                onChange={(event) => setHistoryAggregation(event.target.value as HistoryAggregation)}
              >
                {historyAggregations.map((kind) => (
                  <option key={kind} value={kind}>
                    {t(aggregationLabels[kind])}
                  </option>
                ))}
              </SelectField>
              <ActionButton
                type="submit"
                label={t('flow.add')}
                disabled={namedPoints ? !isNamedReading(pointName) : !historyQuantity}
              />
            </form>
          )}
          {sourceKind === 'daily' && dailyChoice === otherField && (
            <form
              className="authoring-flow-search"
              onSubmit={(event) => {
                event.preventDefault();
                const field = dailyField.trim();
                if (!field) return;
                onEdit(addDailyInput(manifest, field, dailyUnit.trim() || null));
                setDailyField('');
                setDailyUnit('');
                setDailyChoice('');
                setSourceKind('');
              }}
            >
              <TextField
                label={t('flow.dailyField')}
                value={dailyField}
                maxLength={128}
                onChange={(event) => setDailyField(event.target.value)}
              />
              <TextField
                label={t('flow.dailyUnit')}
                value={dailyUnit}
                maxLength={64}
                onChange={(event) => setDailyUnit(event.target.value)}
              />
              <ActionButton type="submit" label={t('flow.add')} disabled={!dailyField.trim()} />
            </form>
          )}
          {sourceKind === 'external' && (
            <form
              className="authoring-flow-search authoring-flow-point"
              onSubmit={(event) => {
                event.preventDefault();
                if (!externalPointPattern.test(pointName) || !externalSourceKey) return;
                const id = peekNextInputId(manifest);
                onEdit(
                  addCurrentInput(manifest, {
                    quantity: pointName,
                    capabilityId: 'engineering.current',
                    unit: pointUnit.trim() || null,
                    adapters: [],
                  }),
                );
                onHint(id, { inputId: id, externalSource: externalSourceKey });
                setPointName('');
                setPointUnit('');
                setExternalSourceKey('');
                setSourceKind('');
              }}
            >
              <SelectField
                label={t('guided.externalSource')}
                value={externalSourceKey}
                onChange={(event) => setExternalSourceKey(event.target.value)}
              >
                <option value="">{t('flow.chooseInput')}</option>
                {externalSources.map((source) => (
                  <option key={source.key} value={source.key ?? ''}>
                    {source.displayName ?? source.key}
                  </option>
                ))}
              </SelectField>
              <PointFields
                name={pointName}
                unit={pointUnit}
                suggestions={[]}
                onName={setPointName}
                onUnit={setPointUnit}
              />
              <ActionButton
                type="submit"
                label={t('flow.add')}
                disabled={!externalPointPattern.test(pointName) || !externalSourceKey}
              />
            </form>
          )}
        </div>
      )}
    </>
  );
}

export function InputsEditor({
  providerKey,
  externalSources,
  manifest,
  hints,
  onEdit,
  onHint,
  notes,
  onNote,
}: {
  providerKey: string;
  externalSources: NonNullable<GuidedProviderResponse['externalSources']>;
  manifest: string;
  hints: GuidedSourceHintRequest[];
  onEdit: (next: string) => void;
  onHint: (inputId: string, next: GuidedSourceHintRequest | null) => void;
  /** The inputs' notes by name, kept with the logic; without `onNote` the cards show none. */
  notes?: Record<string, string>;
  onNote?: (name: string, note: string | undefined) => void;
}) {
  const inputs = useMemo(() => inputsOf(manifest), [manifest]);

  return (
    <Section title={t('flow.inputsTitle')}>
      {inputs.length === 0 && (
        <Notice tone="info" announce={false}>
          {t('flow.inputsGuide')}
        </Notice>
      )}
      {inputs.length > 0 && (
        <ul className="authoring-flow-inputs">
          {inputs.map((input) => {
            const id = text(input.id);
            return (
              <li key={id} className="authoring-flow-input">
                <InputCard
                  input={input}
                  manifest={manifest}
                  externalSources={externalSources}
                  hints={hints}
                  onEdit={onEdit}
                  onHint={onHint}
                  note={notes?.[inputName(input)]}
                  onNote={onNote && ((note) => onNote(inputName(input), note))}
                />
              </li>
            );
          })}
        </ul>
      )}
      <AddInput
        providerKey={providerKey}
        externalSources={externalSources}
        manifest={manifest}
        onEdit={onEdit}
        onHint={onHint}
      />
    </Section>
  );
}
