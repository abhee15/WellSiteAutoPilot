import { Trash2 } from 'lucide-react';
import type { GuidedProviderResponse, GuidedSourceHintRequest } from '../api/generated/v1/types.gen';
import { ActionButton } from '../components/ActionButton';
import { NumberField, SelectField, ToggleField } from '../components/FormFields';
import { t } from '../localization';
import type { MessageKey } from '../localization';
import { CardHead, useStepNote } from './AuthoringCard';
import { formatDuration } from './executionDetail';
import { useGuardedRemove, useSharedAuthoringNames } from './AuthoringNames';
import { SetpointLocationFields } from './AuthoringSetpointFields';
import {
  alarmCapability,
  attributeCapability,
  dailyCapability,
  historyCapability,
  inputIsOptional,
  inputName,
  inputsOf,
  removeInput,
  scalarCurrentCapability,
  setInputMaximumAge,
  setInputOptional,
  setSetpointLocation,
  setpointCapability,
  wellTestCapability,
  wellTestValidCapability,
} from './contractManifest';
import type { HistoryAggregation } from './contractManifest';

// Labels for where an input reads from and how a history window is summarised. The Workflow list, the review page and
// any view of a single step show inputs the same way, so the wording lives here once.
export const sourceLabels = {
  current: 'flow.sourceCurrent',
  daily: 'flow.sourceDaily',
  wellTest: 'flow.sourceWellTest',
  wellTestValid: 'flow.sourceWellTestValid',
  setpoint: 'flow.sourceSetpoint',
  alarm: 'flow.sourceAlarm',
  attribute: 'flow.sourceAttribute',
  history: 'flow.sourceHistory',
  external: 'flow.sourceExternal',
} as const;
/**
 * The sources an author can declare an input from, by the capability an adapter's read is served under. A read under any
 * other capability (a well's identity details, a list of applicable quantities) is the adapter's own business, not an input.
 */
export const declarableSources: Readonly<Record<string, Exclude<keyof typeof sourceLabels, 'external'>>> = {
  [scalarCurrentCapability]: 'current',
  [historyCapability]: 'history',
  [dailyCapability]: 'daily',
  [wellTestCapability]: 'wellTest',
  [wellTestValidCapability]: 'wellTestValid',
  [setpointCapability]: 'setpoint',
  [alarmCapability]: 'alarm',
  [attributeCapability]: 'attribute',
};
/** The source an input was declared from, by its capability; the adapters page names each read with the same labels. */
export const sourceOf = (capability: unknown): keyof typeof sourceLabels =>
  (typeof capability === 'string' && declarableSources[capability]) || 'current';
export const aggregationLabels: Record<HistoryAggregation, MessageKey> = {
  last: 'flow.aggregationLast',
  min: 'flow.aggregationMin',
  max: 'flow.aggregationMax',
  average: 'flow.aggregationAverage',
  sum: 'flow.aggregationSum',
  count: 'flow.aggregationCount',
};

export const text = (value: unknown) => (typeof value === 'string' ? value : '');

/** How a history input reads: its reduction and, when it has one, its window in minutes or hours ("Average, 6 h"). */
export function historyLabel(input: Record<string, unknown>): string {
  const aggregation = t(aggregationLabels[text(input.aggregation) as HistoryAggregation]);
  return typeof input.windowMinutes === 'number'
    ? t('flow.historySummary', { aggregation, window: formatDuration(input.windowMinutes * 60_000) })
    : aggregation;
}

/**
 * One input already on the draft: its card head (where it reads from and how), the settings an author can change
 * after adding it and its note. A setpoint can be pointed at another group, ordinal, element or unit here, since group and
 * element names differ between controllers (a draft started from a sample reads the sample's suggestion until then).
 * Shared by the Workflow section list and any view that edits a single step. The caller
 * supplies the card's container. The note is kept with the logic, by the input's name, so it is shown only when the
 * caller passes `onNote`.
 */
export function InputCard({
  input,
  manifest,
  externalSources,
  hints,
  onEdit,
  onHint,
  note: noteText,
  onNote,
}: {
  input: Record<string, unknown>;
  manifest: string;
  externalSources: NonNullable<GuidedProviderResponse['externalSources']>;
  hints: GuidedSourceHintRequest[];
  onEdit: (next: string) => void;
  onHint: (inputId: string, next: GuidedSourceHintRequest | null) => void;
  note?: string;
  onNote?: (next: string | undefined) => void;
}) {
  const id = text(input.id);
  const guard = useGuardedRemove(useSharedAuthoringNames());
  const name = inputName(input);
  const note = useStepNote(name, noteText, onNote);
  const setpoint = input.requiredCapability === setpointCapability;
  // Another input under the same name still answers every read of it, so removing this one breaks nothing.
  const sharesName = inputsOf(manifest).filter((item) => inputName(item) === name).length > 1;
  const remove = () => {
    onEdit(removeInput(manifest, id));
    onHint(id, null);
  };
  // Inputs come from the module's own provider unless added from an external source; only those say so.
  const externalSource = hints.find((hint) => hint.inputId === id)?.externalSource ?? '';
  return (
    <>
      <CardHead
        tag={externalSource ? t('flow.tagExternal') : t('flow.tagWellData')}
        name={name}
        meta={[
          input.requiredCapability === historyCapability
            ? historyLabel(input)
            : t(sourceLabels[sourceOf(input.requiredCapability)]),
          text(input.alias) && text(input.quantity),
          Array.isArray(input.values) && t('flow.inputChoices', { values: (input.values as string[]).join(', ') }),
          text(input.windowMinutesFrom) && t('flow.inputWindowFrom', { name: text(input.windowMinutesFrom) }),
          text(input.where) && t('flow.inputFilter', { filter: text(input.where) }),
          text(input.canonicalUnit),
        ]}
        actions={
          <>
            {note.add}
            <ToggleField
              label={t('flow.inputRequired')}
              checked={!inputIsOptional(input)}
              onChange={(event) => onEdit(setInputOptional(manifest, id, !event.target.checked))}
            />
            <ActionButton
              label={t('flow.removeInput')}
              icon={Trash2}
              iconOnly
              variant="quiet"
              onClick={() => (sharesName ? remove() : guard.remove('input', name, remove))}
            />
          </>
        }
      />
      {guard.notice}
      <div className="authoring-card-body">
        {setpoint ? (
          <SetpointLocationFields
            quantity={text(input.quantity)}
            unit={text(input.canonicalUnit)}
            onChange={(quantity, unit) => onEdit(setSetpointLocation(manifest, id, quantity, unit))}
          />
        ) : (
          // A setpoint is stamped when read, so the server refuses an age limit on one; other inputs may set one.
          <NumberField
            label={t('flow.maximumAge')}
            helper={t('flow.maximumAgeHelp')}
            min={1}
            step={1}
            value={typeof input.maximumAgeSeconds === 'number' ? input.maximumAgeSeconds : ''}
            onChange={(event) =>
              onEdit(setInputMaximumAge(manifest, id, event.target.value === '' ? null : Number(event.target.value)))
            }
          />
        )}
        {externalSource && (
          <SelectField
            label={t('flow.inputReadFrom')}
            value={externalSource}
            onChange={(event) => {
              const value = event.target.value;
              onHint(id, value ? { inputId: id, externalSource: value } : null);
            }}
          >
            <option value="">{t('flow.inputReadFromProvider')}</option>
            {externalSources.map((source) => (
              <option key={source.key} value={source.key ?? ''}>
                {source.displayName ?? source.key}
              </option>
            ))}
          </SelectField>
        )}
      </div>
      {note.field}
    </>
  );
}
