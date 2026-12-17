import { Trash2 } from 'lucide-react';
import type { GuidedProviderResponse, GuidedSourceHintRequest } from '../api/generated/v1/types.gen';
import { ActionButton } from '../components/ActionButton';
import { NumberField, RadioGroup, SelectField } from '../components/FormFields';
import { t } from '../localization';
import type { MessageKey } from '../localization';
import { CardHead } from './AuthoringCard';
import {
  alarmCapability,
  dailyCapability,
  historyCapability,
  inputIsOptional,
  inputName,
  removeInput,
  setInputMaximumAge,
  setInputOptional,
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
  history: 'flow.sourceHistory',
  external: 'flow.sourceExternal',
} as const;
export const sourceOf = (capability: unknown): keyof typeof sourceLabels =>
  capability === dailyCapability
    ? 'daily'
    : capability === wellTestCapability
      ? 'wellTest'
      : capability === wellTestValidCapability
        ? 'wellTestValid'
        : capability === setpointCapability
          ? 'setpoint'
          : capability === alarmCapability
            ? 'alarm'
            : 'current';
export const aggregationLabels: Record<HistoryAggregation, MessageKey> = {
  last: 'flow.aggregationLast',
  min: 'flow.aggregationMin',
  max: 'flow.aggregationMax',
  average: 'flow.aggregationAverage',
  sum: 'flow.aggregationSum',
  count: 'flow.aggregationCount',
};

export const text = (value: unknown) => (typeof value === 'string' ? value : '');

/**
 * One input already on the draft: its card head (where it reads from and how) and the settings an author can change
 * after adding it. Shared by the Workflow section list and any view that edits a single step. The caller supplies the
 * card's container.
 */
export function InputCard({
  input,
  manifest,
  externalSources,
  hints,
  onEdit,
  onHint,
}: {
  input: Record<string, unknown>;
  manifest: string;
  externalSources: NonNullable<GuidedProviderResponse['externalSources']>;
  hints: GuidedSourceHintRequest[];
  onEdit: (next: string) => void;
  onHint: (inputId: string, next: GuidedSourceHintRequest | null) => void;
}) {
  const id = text(input.id);
  // Inputs come from the module's own provider unless added from an external source; only those say so.
  const externalSource = hints.find((hint) => hint.inputId === id)?.externalSource ?? '';
  return (
    <>
      <CardHead
        tag={externalSource ? t('flow.tagExternal') : t('flow.tagWellData')}
        name={inputName(input)}
        meta={[
          input.requiredCapability === historyCapability
            ? input.windowMinutes == null
              ? t(aggregationLabels[text(input.aggregation) as HistoryAggregation])
              : t('flow.historySummary', {
                  aggregation: t(aggregationLabels[text(input.aggregation) as HistoryAggregation]),
                  minutes: String(input.windowMinutes),
                })
            : t(sourceLabels[sourceOf(input.requiredCapability)]),
          text(input.alias) && text(input.quantity),
          Array.isArray(input.values) && t('flow.inputChoices', { values: (input.values as string[]).join(', ') }),
          text(input.windowMinutesFrom) && t('flow.inputWindowFrom', { name: text(input.windowMinutesFrom) }),
          text(input.where) && t('flow.inputFilter', { filter: text(input.where) }),
          text(input.canonicalUnit),
        ]}
        actions={
          <ActionButton
            label={t('flow.removeInput')}
            icon={Trash2}
            iconOnly
            variant="quiet"
            onClick={() => {
              onEdit(removeInput(manifest, id));
              onHint(id, null);
            }}
          />
        }
      />
      <div className="authoring-card-body">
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
        <RadioGroup
          label={t('flow.inputRequirement')}
          name={`requirement-${id}`}
          value={inputIsOptional(input) ? 'optional' : 'required'}
          options={[
            { value: 'required', label: t('flow.inputRequired') },
            { value: 'optional', label: t('flow.inputOptional') },
          ]}
          onChange={(value) => onEdit(setInputOptional(manifest, id, value === 'optional'))}
        />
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
    </>
  );
}
