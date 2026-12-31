import { Trash2 } from 'lucide-react';
import { useState } from 'react';
import { ActionButton } from '../components/ActionButton';
import { AddNamedStep, AlarmFields, ExpressionField } from './AuthoringLogic';
import { CardHead, useStepNote } from './AuthoringCard';
import { NameField, useAuthoringNames, useGuardedRemove } from './AuthoringNames';
import { SelectField, TextField } from '../components/FormFields';
import { Notice } from '../components/Notice';
import { Section } from '../components/Section';
import { t } from '../localization';
import type { MessageKey } from '../localization';
import {
  auditFormOf,
  nameKinds,
  nameUnits,
  expressionTables,
  namesBefore,
  removeAudit,
  removeState,
  renameProblem,
  setAuditForm,
  setClearAlarms,
  stateKinds,
  stateKindsOf,
  updateAudit,
  updateState,
  outcomeCodeValid,
} from './rulesModel';
import { auditFields, isRequired } from './fieldRequirements';
import type { AuditForm, AuditMode, RulesModel, StateKind } from './rulesModel';

const stateKindLabels: Record<StateKind, MessageKey> = {
  number: 'flow.stateKindNumber',
  bool: 'flow.stateKindBool',
  text: 'flow.stateKindText',
};

const listOf = (value: string) =>
  value
    .split(',')
    .map((item) => item.trim())
    .filter((item) => item !== '');

const code = (value: string) => value.toUpperCase().replace(/ /g, '_');

/** A comma-separated list that keeps what is being typed, so a trailing comma is not eaten before the next name. */
function ListField({
  label,
  helper,
  required,
  value,
  onChange,
}: {
  label: string;
  helper?: string;
  required?: boolean;
  value: string[];
  onChange: (next: string[]) => void;
}) {
  const [text, setText] = useState(value.join(', '));
  return (
    <TextField
      label={label}
      helper={helper}
      required={required}
      value={text}
      onChange={(event) => {
        setText(event.target.value);
        onChange(listOf(event.target.value));
      }}
    />
  );
}

/**
 * One check: its card head, what it tests and what happens when it fails. A check either lists inputs that must equal
 * a value or is a yes or no formula over inputs, settings and previous run state; calculations come after the checks,
 * so a formula can't read them. Shared by the Workflow section list and any view that edits a single step. The caller
 * supplies the card's container.
 */
export function AuditCard({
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
  const item = (rules.audits ?? [])[index];
  const note = useStepNote(item?.id ?? '', item?.note, (next) => onChange(updateAudit(rules, index, { note: next })));
  if (!item) return null;
  const form = auditFormOf(item);
  return (
    <>
      <CardHead
        tag={t('flow.tagAudit')}
        name={item.id}
        meta={[form === 'formula' ? item.check : item.expected && '= ' + item.expected]}
        actions={
          <>
            {note.add}
            <ActionButton
              label={t('flow.removeAudit')}
              icon={Trash2}
              iconOnly
              variant="quiet"
              onClick={() => onChange(removeAudit(rules, index))}
            />
          </>
        }
      />
      <div className="authoring-card-body">
        <SelectField
          label={t('flow.auditForm')}
          value={form}
          onChange={(event) => onChange(setAuditForm(rules, index, event.target.value as AuditForm))}
        >
          <option value="listed">{t('flow.auditFormListed')}</option>
          <option value="formula">{t('flow.auditFormFormula')}</option>
        </SelectField>
        {form === 'listed' ? (
          <>
            <ListField
              label={t('flow.auditElements')}
              helper={inputNames.join(', ')}
              required={isRequired(auditFields, 'elements', item, undefined)}
              value={item.elements ?? []}
              onChange={(elements) => onChange(updateAudit(rules, index, { elements }))}
            />
            <TextField
              label={t('flow.auditExpected')}
              required={isRequired(auditFields, 'expected', item, undefined)}
              value={item.expected ?? ''}
              maxLength={128}
              onChange={(event) => onChange(updateAudit(rules, index, { expected: event.target.value }))}
            />
          </>
        ) : (
          <ExpressionField
            label={t('flow.auditCheck')}
            value={item.check ?? ''}
            names={namesBefore(rules, inputNames, 0)}
            state={stateKindsOf(rules)}
            kinds={nameKinds(rules, names.textInputs)}
            units={nameUnits(rules, names.inputUnits)}
            tables={expressionTables(rules)}
            expect="boolean"
            required={isRequired(auditFields, 'check', item, undefined)}
            onChange={(check) => onChange(updateAudit(rules, index, { check }))}
          />
        )}
        <TextField
          label={t('flow.outcomeCode')}
          required={isRequired(auditFields, 'outcomeCode', item, undefined)}
          error={
            item.onFail.outcomeCode !== '' && !outcomeCodeValid(item.onFail.outcomeCode)
              ? t('flow.outcomeCodeInvalid')
              : undefined
          }
          value={item.onFail.outcomeCode}
          maxLength={128}
          onChange={(event) =>
            onChange(updateAudit(rules, index, { onFail: { ...item.onFail, outcomeCode: code(event.target.value) } }))
          }
        />
        <TextField
          label={t('flow.reasonCode')}
          value={item.onFail.reasonCode ?? ''}
          maxLength={128}
          onChange={(event) =>
            onChange(
              updateAudit(rules, index, {
                onFail: { ...item.onFail, reasonCode: code(event.target.value) || undefined },
              }),
            )
          }
        />
        <TextField
          label={t('flow.reason')}
          helper={t(form === 'formula' ? 'flow.auditFormulaReasonHelp' : 'flow.auditReasonHelp')}
          value={item.onFail.reason ?? ''}
          maxLength={500}
          onChange={(event) =>
            onChange(
              updateAudit(rules, index, {
                onFail: { ...item.onFail, reason: event.target.value || undefined },
              }),
            )
          }
        />
      </div>
      <AlarmFields
        alarm={item.onFail.alarm}
        onChange={(alarm) => onChange(updateAudit(rules, index, { onFail: { ...item.onFail, alarm } }))}
      />
      {note.field}
    </>
  );
}

/** Checks that run before the rules: every listed input must equal the expected value, or the run holds. */
export function AuditsEditor({
  rules,
  inputNames,
  onChange,
}: {
  rules: RulesModel;
  inputNames: string[];
  onChange: (next: RulesModel) => void;
}) {
  const audits = rules.audits ?? [];
  return (
    <Section title={t('flow.auditsTitle')}>
      <Notice tone="info" announce={false}>
        {inputNames.length === 0 ? t('flow.rulesNeedInputs') : t('flow.auditsGuide')}
      </Notice>
      {audits.length > 0 && (
        <SelectField
          label={t('flow.auditMode')}
          value={rules.auditMode ?? 'first'}
          onChange={(event) => onChange({ ...rules, auditMode: event.target.value as AuditMode })}
        >
          <option value="first">{t('flow.auditModeFirst')}</option>
          <option value="all">{t('flow.auditModeAll')}</option>
        </SelectField>
      )}
      {audits.length > 0 && (
        <ul className="authoring-flow-inputs">
          {audits.map((_, index) => (
            <li key={index} className="authoring-flow-input">
              <AuditCard rules={rules} index={index} inputNames={inputNames} onChange={onChange} />
            </li>
          ))}
        </ul>
      )}
      <AddNamedStep kind="audit" rules={rules} inputNames={inputNames} onChange={onChange} />
    </Section>
  );
}

/**
 * One value kept between runs: its card head and kind. Shared by the Workflow section list and any view that edits a
 * single step. The caller supplies the card's container.
 */
export function StateCard({
  rules,
  index,
  inputNames,
  onChange,
}: {
  rules: RulesModel;
  index: number;
  /** The names of the module's inputs, which a state may not take. */
  inputNames: string[];
  onChange: (next: RulesModel) => void;
}) {
  const names = useAuthoringNames(rules, inputNames, onChange);
  const guard = useGuardedRemove(names);
  const item = (rules.state ?? [])[index];
  const note = useStepNote(item?.name ?? '', item?.note, (next) => onChange(updateState(rules, index, { note: next })));
  if (!item) return null;
  return (
    <>
      <CardHead
        tag={t('flow.tagState')}
        name={item.name}
        actions={
          <>
            {note.add}
            <ActionButton
              label={t('flow.removeState')}
              icon={Trash2}
              iconOnly
              variant="quiet"
              onClick={() => guard.remove('state', item.name, () => onChange(removeState(rules, index)))}
            />
          </>
        }
      />
      {guard.notice}
      <div className="authoring-card-body">
        <NameField
          label={t('flow.parameterName')}
          name={item.name}
          problem={renameProblem(rules, 'state', inputNames, index, item.name)}
          check={(name) => renameProblem(rules, 'state', inputNames, index, name)}
          onRename={(name) => names.rename('state', index, name)}
        />
        <SelectField
          label={t('flow.stateKind')}
          value={item.kind}
          onChange={(event) => onChange(updateState(rules, index, { kind: event.target.value as StateKind }))}
        >
          {stateKinds.map((kind) => (
            <option key={kind} value={kind}>
              {t(stateKindLabels[kind])}
            </option>
          ))}
        </SelectField>
      </div>
      {note.field}
    </>
  );
}

/** Values kept between runs of one logic on one asset, and the alarms every run clears. */
export function RunStateEditor({
  rules,
  inputNames,
  onChange,
}: {
  rules: RulesModel;
  inputNames: string[];
  onChange: (next: RulesModel) => void;
}) {
  const state = rules.state ?? [];
  return (
    <Section title={t('flow.stateTitle')}>
      <Notice tone="info" announce={false}>
        {t('flow.stateGuide')}
      </Notice>
      {state.length > 0 && (
        <ul className="authoring-flow-inputs">
          {state.map((_, index) => (
            <li key={index} className="authoring-flow-input">
              <StateCard rules={rules} index={index} inputNames={inputNames} onChange={onChange} />
            </li>
          ))}
        </ul>
      )}
      <AddNamedStep kind="state" rules={rules} inputNames={inputNames} onChange={onChange} />
      <ListField
        label={t('flow.clearAlarms')}
        helper={t('execution.alarmIntentsNotSent')}
        value={rules.clearAlarms ?? []}
        onChange={(ids) => onChange(setClearAlarms(rules, ids))}
      />
    </Section>
  );
}
