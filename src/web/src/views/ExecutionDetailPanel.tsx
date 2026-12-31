import { ContextLink } from '../components/ContextLink';
import { useEffect, useRef, useState } from 'react';
import type { ReactNode } from 'react';
import { CloseButton } from '../components/CloseButton';
import { RefreshCw } from 'lucide-react';
import { ActionButton } from '../components/ActionButton';
import type { AssetResponse, ConfiguredLogicResponse, ExecutionResponse } from '../api/generated/v1/types.gen';
import { hashFor } from '../routing';
import { modeLabel, modeSentence, outcomeLabel, triggerLabel } from '../words';
import { Status } from '../components/Status';
import { useChangeRefresh, useLiveUpdates } from '../live/LiveUpdates';
import { CopyButton } from './CopyButton';
import { describeRunContext, describeRunModule, assetIdentityLabel } from './runContext';
import type { OwnerGroup } from './assetHierarchy';
import { t } from '../localization';
import { Notice } from '../components/Notice';
import {
  ExecutionDetailError,
  fetchExecutionDetail,
  formatDetailTimestamp,
  IN_FLIGHT_EXECUTION_STATUSES,
  previewExecutionOutput,
  executionInputObservations,
  failureProviderMessage,
  historySummary,
  executionProvenance,
  structuredExecutionValues,
  ageWhenRead,
  describeExecutionOutput,
  executionResultSummary,
  humanizeName,
  isGuid,
  prettyExecutionOutput,
  runDuration,
  unitMismatchText,
} from './executionDetail';
import type { ExecutionDetailErrorKind } from './executionDetail';
import '../components/detailFacts.css';
import './executionSummary.css';
import { PanelLoading } from '../components/LoadingIndicator';
import { CodeBlock } from '../components/CodeBlock';
import { CollapsibleSection } from '../components/Section';
import { useProviderName } from '../components/providerNames';

type Props = {
  executionId: string;
  onClose: () => void;
  poll?: boolean;
  context?: ReactNode;
  onObserved?: (detail: ExecutionResponse) => void;
  onAccessLost?: () => void;
  configuredLogic?: readonly ConfiguredLogicResponse[];
  assets?: readonly AssetResponse[];
  assetOwners?: readonly OwnerGroup[];
  /** Saved connection names by id, so a run reads "North field gateway" and not a GUID. Absent when the person may not list connections. */
  connectionNames?: ReadonlyMap<string, string>;
};

/** While a run is in flight: refetch on a change signal, and poll as a fallback (often when no live connection exists). */
const FALLBACK_REFRESH_MS = 2000;
const LIVE_SAFETY_REFRESH_MS = 15000;

export function ExecutionDetailPanel({ executionId, onClose, poll, onObserved, onAccessLost,
  configuredLogic = [], assets = [], assetOwners = [], connectionNames, context }: Props) {
  const [detail, setDetail] = useState<ExecutionResponse | null>(null);
  const [error, setError] = useState<ExecutionDetailErrorKind | null>(null);
  const [isLoading, setIsLoading] = useState(true);
  const [refreshNumber, setRefreshNumber] = useState(0);

  const callbacks = useRef({ onObserved, onAccessLost });
  useEffect(() => { callbacks.current = { onObserved, onAccessLost }; }, [onObserved, onAccessLost]);
  const { state: liveState, pollIntervalMs } = useLiveUpdates();
  const inFlight = detail !== null && IN_FLIGHT_EXECUTION_STATUSES.includes(detail.status ?? '');
  // Completed selections also need reauthorization after changes; aging out of a bounded
  // workspace list is not evidence of revoked access.
  useChangeRefresh(['executions'], () => setRefreshNumber(n => n + 1));
  useEffect(() => {
    if (!poll) return;
    const delay = inFlight
      ? liveState === 'connected' ? LIVE_SAFETY_REFRESH_MS : FALLBACK_REFRESH_MS
      : pollIntervalMs;
    const timer = window.setTimeout(() => setRefreshNumber(n => n + 1), delay);
    return () => window.clearTimeout(timer);
  }, [detail, poll, inFlight, liveState, pollIntervalMs]);

  useEffect(() => {
    const controller = new AbortController();
    let active = true;
    // The panel remounts for each run, so the first load starts empty; a refresh keeps what is on screen
    // until the new answer arrives, and keeps it if the refresh fails.
    setIsLoading(true);

    void fetchExecutionDetail(executionId, controller.signal)
      .then(value => {
        if (active && !controller.signal.aborted) {
          setDetail(value);
          setError(null);
          setIsLoading(false);
          callbacks.current.onObserved?.(value);
        }
      })
      .catch(reason => {
        if (!active || controller.signal.aborted) return;
        if (reason instanceof ExecutionDetailError && ['accessDenied', 'notFound'].includes(reason.kind)) {
          callbacks.current.onAccessLost?.();
          setDetail(null);
        }
        setError(reason instanceof ExecutionDetailError ? reason.kind : 'unavailable');
        setIsLoading(false);
      });

    // Closing, changing selection, or changing the session unmounts this
    // component, revoking its old data and cancelling its in-flight request.
    return () => {
      active = false;
      controller.abort();
    };
  }, [executionId, refreshNumber]);

  const errorMessages: Record<ExecutionDetailErrorKind, string> = {
    invalidRequest: t('execution.invalidRequest'),
    accessDenied: t('execution.accessDenied'),
    notFound: t('execution.notFound'),
    unavailable: t('execution.unavailable'),
    invalidResponse: t('execution.invalidResponse'),
  };


  return (
    <section id="execution-details" className="execution-detail" role="region"
      aria-label={t('execution.heading')}>
      <div className="execution-detail-header">
        <h3>{t('execution.heading')}</h3>
        <div className="execution-detail-actions">
          <ActionButton icon={RefreshCw} iconOnly label={t('execution.refresh')} busy={isLoading}
            onClick={() => setRefreshNumber(value => value + 1)} />
          <CloseButton onClick={onClose} />
        </div>
      </div>
      {isLoading && !detail && <PanelLoading label={t('execution.loading')} />}
      {error && <Notice tone="error">{errorMessages[error]}</Notice>}
      {detail && context}
      {detail && <ExecutionDetailContent detail={detail} configuredLogic={configuredLogic} assets={assets}
        assetOwners={assetOwners} connectionNames={connectionNames} />}
    </section>
  );
}

/** The saved connection's name, or a short id when the name is not known to this person. */
function sourceName(source: string | null | undefined, names: ReadonlyMap<string, string> | undefined,
  providerName: (keyOrSource?: string | null) => string): string {
  if (!source || source === '—') return '—';
  // A reading's own source is written by its adapter ("cygnet", "foresite:controller-scan"): it names the provider.
  if (!isGuid(source)) return providerName(source);
  return names?.get(source) ?? t('execution.connectionUnnamed', { id: source });
}

/** Pure view to keep response rendering testable independently of network effects. */
export function ExecutionDetailContent({ detail, configuredLogic = [], assets = [], assetOwners = [], connectionNames }: {
  detail: ExecutionResponse;
  configuredLogic?: readonly ConfiguredLogicResponse[];
  assets?: readonly AssetResponse[];
  assetOwners?: readonly OwnerGroup[];
  connectionNames?: ReadonlyMap<string, string>;
}) {
  const context = describeRunContext(detail, configuredLogic, assets, assetOwners);
  const names = describeRunModule(detail, configuredLogic);
  const providerName = useProviderName();
  const moduleLabel = names.moduleName ?? detail.moduleId;
  const outcome = outcomeLabel(detail.resultCode ?? detail.failureCode);
  const provenance = executionProvenance(detail);
  const duration = runDuration(detail);
  const observations = executionInputObservations(detail.outputJson);
  const providerSaid = detail.status === 'Failed' ? failureProviderMessage(detail.failureCode, observations) : null;
  const resultRows = describeExecutionOutput(detail.outputJson);
  const result = executionResultSummary(detail.outputJson);
  const ruleTitle = detail.status === 'Failed' ? null : result.rule?.title ?? null;
  const ruleReason = detail.status === 'Failed' ? null : result.rule?.reason ?? null;
  const hasOtherOutputs = result.recommendations.length + result.controlIntents.length + result.stateUpdates.length + result.alarmIntents.length + result.actionGroups.length + result.decisions.length > 0;
  const quantity = (value: number | null, unit: string | null) => value === null ? null
    : new Intl.NumberFormat(undefined, { maximumSignificantDigits: 17 }).format(value) + (unit ? ` ${unit}` : '');
  const linkedLogic = Boolean(detail.logicInstanceId && context.logicName);
  const moduleText = linkedLogic
    ? moduleLabel && (detail.moduleVersion
      ? t('execution.moduleLine', { module: moduleLabel, version: detail.moduleVersion })
      : t('execution.moduleOnly', { module: moduleLabel }))
    : detail.moduleVersion ? t('execution.moduleVersion', { version: detail.moduleVersion }) : null;
  const structuredValues = structuredExecutionValues(detail.outputJson);
  const raw = previewExecutionOutput(prettyExecutionOutput(detail.outputJson));
  const technical: Array<[string, string | null | undefined, boolean]> = [
    [t('execution.logicInstance'), detail.logicInstanceId, true],
    [t('execution.revision'), detail.configurationRevisionId, true],
    [t('execution.asset'), detail.assetExternalId ?? detail.assetId, false],
    [t('execution.quantity'), detail.quantity, false],
    [t('execution.contract'), String(detail.requestContractVersion ?? '—'), false],
    [t('execution.pinnedPackage'), provenance?.packageSha256, true],
    [t('execution.result'), detail.resultCode, false],
    [t('execution.failure'), detail.failureCode, false],
    [t('execution.correlation'), detail.correlationId, true],
    [t('execution.id'), detail.executionId, true],
  ];

  return (
    <>
      <div className="run-summary" aria-label={t('execution.summary')}>
        <p className="run-summary-lead">
          <Status value={detail.status} />
          {/* The rule's own title when the run names the rule that decided it, else the outcome in words (gap 64). */}
          {(ruleTitle ?? outcome.text) && <span title={outcome.code ?? undefined}>{ruleTitle ?? outcome.text}</span>}
        </p>
        <dl className="detail-facts">
          {providerSaid && <div><dt>{t('execution.providerMessage')}</dt><dd>{providerSaid}</dd></div>}
          {ruleReason && <div><dt>{t('execution.ruleReason')}</dt><dd title={result.rule?.reasonCode ?? undefined}>{ruleReason}</dd></div>}
          <div><dt>{t('execution.summaryLogic')}</dt><dd>
            {detail.logicInstanceId && context.logicName
              ? <ContextLink appearance="record" href={hashFor('logic', detail.logicInstanceId)} label={context.logicName} />
              : (moduleLabel ?? '—')}
            {context.revisionNumber && <small>{t('setup.revision', { number: context.revisionNumber })}</small>}
            {moduleText && <small>{moduleText}</small>}
          </dd></div>
          {context.assetIds.length > 0 && <div><dt>{t('execution.summaryAssets')}</dt><dd>
            {context.assetIds.map((id, index) => <span key={id}>
              {index > 0 && ', '}<ContextLink appearance="record" href={hashFor('assets', id)} label={context.assetLabels[index]} />
            </span>)}
          </dd></div>}
          <div><dt>{t('execution.runType')}</dt><dd>
            {triggerLabel(detail.trigger)}
            {detail.scheduledForUtc && <small>{t('execution.scheduledFor', { time: formatDetailTimestamp(detail.scheduledForUtc) })}</small>}
          </dd></div>
          {detail.mode && <div><dt>{t('execution.mode')}</dt><dd title={modeSentence(detail.mode)}>{modeLabel(detail.mode)}</dd></div>}
          <div><dt>{t('execution.requested')}</dt><dd>{formatDetailTimestamp(detail.requestedAtUtc)}</dd></div>
          {detail.completedAtUtc && <div><dt>{t('execution.completed')}</dt><dd>
            {formatDetailTimestamp(detail.completedAtUtc)}
            {duration && <small>{t('execution.duration')}: {duration}</small>}
          </dd></div>}
        </dl>
      </div>
      {structuredValues.length > 0 && <section className="detail-section run-section" aria-label={t('execution.structured')}>
        <h4 className="detail-section-title">{t('execution.structured')}</h4>
        {structuredValues.map((value, index) => <CollapsibleSection key={index} quiet
          title={`${t(value.kind === 'Input' ? 'execution.structuredInput' : 'execution.structuredResult')}: ${humanizeName(value.label)} · ${value.schemaId}`}>
          <CodeBlock label={humanizeName(value.label)}>{value.json}</CodeBlock>
        </CollapsibleSection>)}
      </section>}
      {observations.length > 0 && <section className="detail-section run-section" aria-label={t('shadow.observations')}>
        <h4 className="detail-section-title">{t('shadow.observations')}</h4>
        <ul className="run-inputs">{observations.map((o, index) => {
          const input = outcomeLabel(o.outcomeCode);
          const age = ageWhenRead(o.timestampUtc, o.retrievedAtUtc);
          const units = unitMismatchText(o.unit, o.declaredUnit);
          return <li key={index} className="run-input">
            <div className="run-input-head">
              <strong title={o.requirementId}>{humanizeName(names.inputNames.get(o.requirementId) ?? o.quantity)}</strong>
              <span>{assetIdentityLabel(o.assetId, assets, assetOwners)}</span>
            </div>
            <p className="run-input-value">
              {o.value === null ? '—' : new Intl.NumberFormat(undefined, { maximumSignificantDigits: 17 }).format(o.value)}
              {o.unit ? ` ${o.unit}` : ''}
              <Status value={o.quality} />
            </p>
            <dl className="detail-facts">
              <div><dt>{t('execution.measuredAt')}</dt><dd>{formatDetailTimestamp(o.timestampUtc)}
                {age && <small>{age}</small>}
                {o.timestampKind === 'UnverifiedScan' && <small>{t('execution.unverifiedScan')}</small>}</dd></div>
              {o.retrievedAtUtc && <div><dt>{t('execution.retrieved')}</dt><dd>{formatDetailTimestamp(o.retrievedAtUtc)}</dd></div>}
              {o.history && <div><dt>{t('execution.historyWindow')}</dt><dd>{historySummary(o.history)}
                <small>{formatDetailTimestamp(o.history.windowStartUtc)} – {formatDetailTimestamp(o.history.windowEndUtc)}</small></dd></div>}
              <div><dt>{t('shadow.source')}</dt><dd title={o.source === '—' || isGuid(o.source) ? undefined : o.source}>{sourceName(o.source, connectionNames, providerName)}</dd></div>
              {input.text && <div><dt>{t('execution.inputOutcome')}</dt><dd title={input.code ?? undefined}>{input.text}</dd></div>}
              {o.providerMessage && <div><dt>{t('execution.providerMessage')}</dt><dd>{o.providerMessage}</dd></div>}
              {units && <div><dt>{t('execution.unit')}</dt><dd>{units}</dd></div>}
            </dl>
          </li>;
        })}</ul>
      </section>}
      {provenance && provenance.connections!.length > 0 && <section className="detail-section run-section" aria-label={t('execution.savedSources')}>
        <h4 className="detail-section-title">{t('execution.savedSources')}</h4>
        <ul>{provenance.connections!.map(connection => <li key={`${connection.connectionId}:${connection.revision}`}>
          {t('execution.connectionRevision', { connection: sourceName(connection.connectionId, connectionNames, providerName),
            revision: connection.revision ?? 0, count: connection.assetCount ?? 0 })}
        </li>)}</ul>
        {provenance.connectionsTruncated && <p>{t('execution.connectionsTruncated')}</p>}
      </section>}
      {(result.engineering.length > 0 || resultRows.length > 0) && <section className="detail-section run-section" aria-label={t('execution.result.heading')}>
        <h4 className="detail-section-title">{t('execution.result.heading')}</h4>
        <dl className="detail-facts">
          {result.engineering.map((item, index) => {
            const label = item.assetId ? assetIdentityLabel(item.assetId, assets, assetOwners) : humanizeName(item.id);
            // A result id and its quantity often read the same ("Run hours"); say each name once, and not again under itself.
            const names = [...new Set([humanizeName(item.id), item.quantity ? humanizeName(item.quantity) : ''])]
              .filter(name => name && name !== label);
            return <div key={`${item.id}:${item.assetId}:${index}`}>
              <dt>{label}</dt>
              <dd>{quantity(item.value, item.unit)}{names.length > 0 && <small>{names.join(' · ')}</small>}</dd>
            </div>;
          })}
          {resultRows.map(row => <div key={row.label}><dt>{row.label}</dt><dd>{row.value}</dd></div>)}
        </dl>
        {!hasOtherOutputs && <p className="run-result-note">{t('execution.noOtherOutputs')}</p>}
      </section>}
      {result.decisions.length > 0 && <section className="detail-section run-section" aria-label={t('execution.decisions')}>
        <h4 className="detail-section-title">{t('execution.decisions')}</h4>
        <ul>{result.decisions.map(item => <li key={item.decisionId}>
          <strong>{item.decisionId}</strong> · {item.ruleId ? t('execution.decisionRule', { rule: item.title ?? item.ruleId }) : t('execution.decisionNoRule')}
          {item.reason && <div className="run-result-note" title={item.reasonCode ?? undefined}>{item.reason}</div>}
        </li>)}</ul>
      </section>}
      {result.recommendations.length > 0 && <section className="detail-section run-section" aria-label={t('execution.recommendations')}>
        <h4 className="detail-section-title">{t('execution.recommendations')}</h4>
        <ul>{result.recommendations.map((item, index) => <li key={index}>
          <strong>{item.title}</strong>
          {item.value !== null && <> · {t('execution.suggestedValue', { value: quantity(item.value, item.unit) ?? '' })}</>}
          {item.detail && <div className="run-result-note">{item.detail}</div>}
          {item.assetId && <div className="run-result-note">{assetIdentityLabel(item.assetId, assets, assetOwners)}</div>}
        </li>)}</ul>
      </section>}
      {result.controlIntents.length > 0 && <section className="detail-section run-section" aria-label={t('execution.controlIntents')}>
        <h4 className="detail-section-title">{t('execution.controlIntents')}</h4>
        <ul>{result.controlIntents.map((item, index) => {
          const reason = outcomeLabel(item.reasonCode);
          return <li key={index}>
            <strong>{humanizeName(item.command)}</strong>
            {item.value !== null && <> · {t('execution.requestedValue', { value: quantity(item.value, item.unit) ?? '' })}</>}
            {item.assetId && <div className="run-result-note">{assetIdentityLabel(item.assetId, assets, assetOwners)}</div>}
            {reason.text && <div className="run-result-note" title={reason.code ?? undefined}>{t('execution.intentReason', { reason: reason.text })}</div>}
          </li>;
        })}</ul>
        {detail.mode === 'Shadow' && <p className="run-result-note">{t('execution.intentsNotSent')}</p>}
      </section>}
      {result.alarmIntents.length > 0 && <section className="detail-section run-section" aria-label={t('execution.alarmIntents')}>
        <h4 className="detail-section-title">{t('execution.alarmIntents')}</h4>
        <ul>{result.alarmIntents.map((item, index) => <li key={index}>
          <strong>{item.alarmId}</strong> · {t(item.action === 'set' ? 'execution.alarmSet' : 'execution.alarmClear')}
          {item.source && <div className="run-result-note">{t('execution.alarmSource', { source: item.source })}</div>}
        </li>)}</ul>
        <p className="run-result-note">{t('execution.alarmIntentsNotSent')}</p>
      </section>}
      {result.actionGroups.map(group => <section key={group.groupId} className="detail-section run-section" aria-label={t('execution.actionGroup', { group: group.groupId })}>
        <h4 className="detail-section-title">{t(group.status === 'held' ? 'execution.actionGroupHeld' : 'execution.actionGroupApplied', { group: group.groupId })}</h4>
        <ul>{group.members.map(member => <li key={member.setpoint}>
          <strong>{member.setpoint}</strong> · {member.changed ? t('execution.actionGroupChange', { from: member.previousValue, to: member.suggestedValue, unit: member.unit ?? '' }) : t('execution.actionGroupUnchanged', { value: member.previousValue, unit: member.unit ?? '' })}
        </li>)}</ul>
        {group.reason && <div className="run-result-note" title={group.reasonCode ?? undefined}>{t('execution.intentReason', { reason: group.reason })}</div>}
        {group.rollback.length > 0 && <>
          <div className="run-result-note">{t('execution.actionGroupRollback')}</div>
          <ul>{group.rollback.map(step => <li key={step.setpoint}><strong>{step.setpoint}</strong> · {t('execution.actionGroupRestore', { value: step.value, unit: step.unit ?? '' })}</li>)}</ul>
        </>}
      </section>)}
      {result.stateUpdates.length > 0 && <section className="detail-section run-section" aria-label={t('execution.stateUpdates')}>
        <h4 className="detail-section-title">{t('execution.stateUpdates')}</h4>
        <dl className="detail-facts">{result.stateUpdates.map(row => <div key={row.label}><dt>{row.label}</dt><dd>{row.value}</dd></div>)}</dl>
      </section>}
      <CollapsibleSection title={t('execution.technical')} quiet className="run-technical">
        <dl className="execution-detail-grid">
          {technical.map(([label, value, copyable]) => <div key={label}>
            <dt>{label}</dt>
            <dd>{value || '—'}{copyable && value && <CopyButton value={value} label={label} />}</dd>
          </div>)}
        </dl>
        {raw.text && <>
          <h4 className="detail-section-title">{t('execution.rawOutput')}</h4>
          <CodeBlock label={t('execution.rawOutput')}>{raw.text}</CodeBlock>
          {raw.truncated && <p className="run-result-note">{t('execution.truncated')}</p>}
        </>}
      </CollapsibleSection>
    </>
  );
}
