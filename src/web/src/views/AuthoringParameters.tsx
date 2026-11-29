import { useState } from 'react';
import { Trash2 } from 'lucide-react';
import { ActionButton } from '../components/ActionButton';
import { CardHead } from './AuthoringCard';
import { CheckboxField, NumberField, SelectField, TextField } from '../components/FormFields';
import { Section } from '../components/Section';
import { t } from '../localization';
import type { MessageKey } from '../localization';
import {
  addParameter,
  parameterKinds,
  parameterProblems,
  removeParameter,
  setParameterKind,
  updateParameter,
} from './rulesModel';
import type { ParameterKind, ParameterProblem, RulesModel } from './rulesModel';

const problemCopy: Record<
  ParameterProblem,
  | 'flow.problemName'
  | 'flow.problemDuplicate'
  | 'flow.problemDefault'
  | 'flow.problemRange'
  | 'flow.problemOutside'
  | 'flow.problemValues'
> = {
  name: 'flow.problemName',
  duplicate: 'flow.problemDuplicate',
  default: 'flow.problemDefault',
  range: 'flow.problemRange',
  outside: 'flow.problemOutside',
  values: 'flow.problemValues',
};

const kindLabels: Record<ParameterKind, MessageKey> = {
  number: 'flow.parameterKindNumber',
  bool: 'flow.parameterKindBool',
  enum: 'flow.parameterKindEnum',
};

const numberOf = (value: string) => (value === '' ? null : Number(value));

/** Settings of the module: numbers an author chooses once, optionally changeable when the module is assigned. */
export function ParametersEditor({
  rules,
  takenNames,
  onChange,
}: {
  rules: RulesModel;
  takenNames: string[];
  onChange: (next: RulesModel) => void;
}) {
  const [name, setName] = useState('');
  const problems = parameterProblems(rules, takenNames);

  return (
    <Section title={t('flow.parametersTitle')}>
      {rules.parameters.length > 0 && (
        <ul className="authoring-flow-inputs">
          {rules.parameters.map((item, index) => {
            const problem = problems.get(index);
            return (
              <li key={index} className="authoring-flow-input">
                <CardHead
                  tag={t('flow.tagSetting')}
                  name={item.id || t('flow.unnamed')}
                  meta={[item.default !== null && item.default + (item.unit ? ' ' + item.unit : '')]}
                  actions={
                    <ActionButton
                      label={t('flow.removeParameter')}
                      icon={Trash2}
                      iconOnly
                      variant="quiet"
                      onClick={() => onChange(removeParameter(rules, index))}
                    />
                  }
                />
                <div className="authoring-card-body">
                  <TextField
                    label={t('flow.parameterName')}
                    value={item.id}
                    maxLength={64}
                    error={problem === 'name' || problem === 'duplicate' ? t(problemCopy[problem]) : undefined}
                    onChange={(event) => onChange(updateParameter(rules, index, { id: event.target.value.trim() }))}
                  />
                  <SelectField
                    label={t('flow.parameterKind')}
                    value={item.kind ?? 'number'}
                    onChange={(event) => onChange(setParameterKind(rules, index, event.target.value as ParameterKind))}
                  >
                    {parameterKinds.map((kind) => (
                      <option key={kind} value={kind}>
                        {t(kindLabels[kind])}
                      </option>
                    ))}
                  </SelectField>
                  {item.kind === 'bool' && (
                    <SelectField
                      label={t('flow.parameterDefaultChoice')}
                      value={String(item.default ?? 0)}
                      onChange={(event) =>
                        onChange(updateParameter(rules, index, { default: Number(event.target.value) }))
                      }
                    >
                      <option value="1">{t('flow.parameterDefaultYes')}</option>
                      <option value="0">{t('flow.parameterDefaultNo')}</option>
                    </SelectField>
                  )}
                  {item.kind === 'enum' && (
                    <>
                      <TextField
                        label={t('flow.parameterValues')}
                        value={(item.values ?? []).join(', ')}
                        error={problem === 'values' ? t(problemCopy.values) : undefined}
                        onChange={(event) => {
                          const values = event.target.value
                            .split(',')
                            .map((value) => value.trim())
                            .filter((value) => value !== '');
                          onChange(
                            updateParameter(rules, index, {
                              values,
                              defaultValue:
                                item.defaultValue && values.includes(item.defaultValue) ? item.defaultValue : undefined,
                            }),
                          );
                        }}
                      />
                      <SelectField
                        label={t('flow.parameterDefaultChoice')}
                        value={item.defaultValue ?? item.values?.[0] ?? ''}
                        error={problem === 'default' ? t(problemCopy.default) : undefined}
                        onChange={(event) =>
                          onChange(updateParameter(rules, index, { defaultValue: event.target.value }))
                        }
                      >
                        {(item.values ?? []).map((value) => (
                          <option key={value} value={value}>
                            {value}
                          </option>
                        ))}
                      </SelectField>
                    </>
                  )}
                  {(item.kind ?? 'number') === 'number' && (
                    <>
                      {!item.optional && (
                        <NumberField
                          label={t('flow.parameterDefault')}
                          value={item.default ?? ''}
                          step="any"
                          error={problem === 'default' || problem === 'outside' ? t(problemCopy[problem]) : undefined}
                          onChange={(event) =>
                            onChange(updateParameter(rules, index, { default: numberOf(event.target.value) }))
                          }
                        />
                      )}{' '}
                      <TextField
                        label={t('flow.parameterUnit')}
                        value={item.unit ?? ''}
                        maxLength={32}
                        onChange={(event) =>
                          onChange(updateParameter(rules, index, { unit: event.target.value || null }))
                        }
                      />
                      <NumberField
                        label={t('flow.parameterMinimum')}
                        value={item.minimum ?? ''}
                        step="any"
                        error={problem === 'range' ? t(problemCopy.range) : undefined}
                        onChange={(event) =>
                          onChange(updateParameter(rules, index, { minimum: numberOf(event.target.value) }))
                        }
                      />
                      <NumberField
                        label={t('flow.parameterMaximum')}
                        value={item.maximum ?? ''}
                        step="any"
                        onChange={(event) =>
                          onChange(updateParameter(rules, index, { maximum: numberOf(event.target.value) }))
                        }
                      />
                    </>
                  )}
                  {(item.kind ?? 'number') === 'number' && (
                    <CheckboxField
                      label={t('flow.parameterOptional')}
                      checked={item.optional === true}
                      onChange={(event) =>
                        onChange(
                          updateParameter(
                            rules,
                            index,
                            event.target.checked ? { optional: true, default: null } : { optional: undefined },
                          ),
                        )
                      }
                    />
                  )}
                  <CheckboxField
                    label={t('flow.parameterAssignable')}
                    checked={item.assignable}
                    onChange={(event) => onChange(updateParameter(rules, index, { assignable: event.target.checked }))}
                  />
                </div>
              </li>
            );
          })}
        </ul>
      )}
      <div className="authoring-add">
        <form
          className="authoring-flow-search"
          onSubmit={(event) => {
            event.preventDefault();
            const next = name.trim();
            if (!next) return;
            onChange(addParameter(rules, next));
            setName('');
          }}
        >
          <TextField
            label={t('flow.parameterName')}
            value={name}
            maxLength={64}
            onChange={(event) => setName(event.target.value)}
          />
          <ActionButton type="submit" label={t('flow.addParameter')} disabled={!name.trim()} />
        </form>
      </div>
    </Section>
  );
}

export const hasParameterProblems = (rules: RulesModel, takenNames: string[]) =>
  parameterProblems(rules, takenNames).size > 0;
