import { useEffect, useRef, useState } from 'react';
import {
  checkGuidedModuleAssetCompatibility,
  previewGuidedModuleInputHistory,
  previewGuidedModuleProductionDays,
  previewGuidedModuleRulesWithLiveInputs,
  previewGuidedModuleSurfaceCards,
} from '../api/generated/v1/sdk.gen';
import type {
  GuidedAssetCompatibilityResponse,
  GuidedHistoryPreviewResponse,
  GuidedProductionDaysPreviewResponse,
  GuidedRulesLivePreviewResponse,
  GuidedSurfaceCardsPreviewResponse,
} from '../api/generated/v1/types.gen';
import { ActionButton } from '../components/ActionButton';
import { SelectField, TextField } from '../components/FormFields';
import { Notice } from '../components/Notice';
import { CollapsibleSection } from '../components/Section';
import { formatAge, formatTimestamp } from '../format';
import { t } from '../localization';
import { outcomeLabel } from '../words';
import { historySummary, unitMismatchText } from './executionDetail';
import { GuidedQuantityDiscovery, type HistoryBounds, type UtcWindow } from './GuidedQuantityDiscovery';
import { GuidedSurfaceCardsPreview } from './GuidedSurfaceCardsPreview';
import { fetchSearch, SEARCH_PAGE_SIZE, type SearchHit } from './assetBrowseApi';
import type { Scenario } from './AuthoringTests';
import { DecisionResults } from './AuthoringDecisions';
import { ConditionsLine, decisionChecksOf } from './ScenarioChecks';

type AssetPreview =
  | { kind: 'rules'; data: GuidedRulesLivePreviewResponse; well: string }
  | { kind: 'history'; data: GuidedHistoryPreviewResponse; siteWindow?: { endLocal: string; timeZoneId: string } }
  | { kind: 'historyTimeError'; message: 'guided.siteTimeUnresolved' | 'guided.siteZoneInvalid' }
  | { kind: 'productionDays'; data: GuidedProductionDaysPreviewResponse; quantity: string }
  | { kind: 'surfaceCards'; data: GuidedSurfaceCardsPreviewResponse }
  | { kind: 'unsupported'; preview: 'productionDays' | 'surfaceCards' };

type Compatibility =
  | { kind: 'checking' }
  | { kind: 'result'; inputs: NonNullable<GuidedAssetCompatibilityResponse['inputs']> }
  | { kind: 'error' }
  | { kind: 'sourceUnavailable' }
  | { kind: 'noInputChecks' };

const compatibilityLabels = {
  Satisfied: 'guided.assetInputSatisfied',
  Unsupported: 'guided.assetInputUnsupported',
  Missing: 'guided.assetInputMissing',
  Rejected: 'guided.assetInputRejected',
  Unavailable: 'guided.assetInputUnavailable',
  External: 'guided.assetInputExternal',
  NotReported: 'guided.assetInputNotReported',
} as const;

/** A run can go ahead with these: the input is read, supplied elsewhere, or optional and never reported here (P241). */
const runnableStatuses = new Set(['Satisfied', 'External', 'NotReported']);

/** Previews a saved draft's rules on a well's live readings and inspects what the provider can supply. Read-only. */
export function GuidedLivePreview({
  draftId,
  revision,
  inputs = [],
  onSaveScenario,
}: {
  draftId: string;
  revision: number;
  inputs?: readonly { id: string; quantity: string; name: string }[];
  onSaveScenario: (scenario: Scenario) => void;
}) {
  const [assetPreview, setAssetPreview] = useState<AssetPreview | null>(null);
  const [query, setQuery] = useState('');
  const [matches, setMatches] = useState<SearchHit[] | null>(null);
  const [more, setMore] = useState(false);
  const [offset, setOffset] = useState(0);
  const [assetId, setAssetId] = useState('');
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);
  const operation = useRef<AbortController | null>(null);
  const compatibilityRequest = useRef<AbortController | null>(null);
  const [compatibility, setCompatibility] = useState<Compatibility | null>(null);
  useEffect(
    () => () => {
      operation.current?.abort();
      compatibilityRequest.current?.abort();
    },
    [],
  );

  function clearCompatibility() {
    compatibilityRequest.current?.abort();
    setCompatibility(null);
  }

  async function checkAsset(selectedAssetId: string) {
    clearCompatibility();
    if (!selectedAssetId) return;
    const controller = new AbortController();
    compatibilityRequest.current = controller;
    setCompatibility({ kind: 'checking' });
    try {
      const { data, error } = await checkGuidedModuleAssetCompatibility({
        path: { id: draftId },
        body: { expectedRevision: revision, assetId: selectedAssetId },
        signal: controller.signal,
      });
      if (controller.signal.aborted) return;
      // An asset without exactly one active imported source is not a provider failure and will not recover on retry.
      if (error && typeof error === 'object' && 'code' in error && error.code === 'GUIDED_LIVE_SOURCE_UNAVAILABLE') {
        setCompatibility({ kind: 'sourceUnavailable' });
        return;
      }
      // An empty checked-input set is neither a provider failure nor proof of compatibility.
      setCompatibility(
        data?.inputs
          ? data.inputs.length
            ? { kind: 'result', inputs: data.inputs }
            : { kind: 'noInputChecks' }
          : { kind: 'error' },
      );
    } catch {
      if (!controller.signal.aborted) setCompatibility({ kind: 'error' });
    }
  }

  async function search(pageOffset: number) {
    const controller = new AbortController();
    operation.current = controller;
    setBusy(true);
    setFailed(false);
    setMatches(null);
    setAssetId('');
    clearCompatibility();
    setAssetPreview(null);
    try {
      const page = await fetchSearch(query.trim(), pageOffset, controller.signal);
      if (controller.signal.aborted) return;
      setMatches(page.filter((asset) => asset.isActive && asset.ownerConnectionId));
      setMore(page.length === SEARCH_PAGE_SIZE);
      setOffset(pageOffset);
    } catch {
      if (!controller.signal.aborted) setFailed(true);
    } finally {
      if (!controller.signal.aborted) setBusy(false);
    }
  }

  async function preview() {
    const controller = new AbortController();
    operation.current = controller;
    setBusy(true);
    setFailed(false);
    setAssetPreview(null);
    try {
      const { data } = await previewGuidedModuleRulesWithLiveInputs({
        path: { id: draftId },
        body: { expectedRevision: revision, assetId },
        signal: controller.signal,
      });
      if (controller.signal.aborted) return;
      if (!data) throw new Error();
      setAssetPreview({ kind: 'rules', data, well: wellName });
    } catch {
      if (!controller.signal.aborted) setFailed(true);
    } finally {
      if (!controller.signal.aborted) setBusy(false);
    }
  }

  async function previewHistory(inputId: string, bounds: HistoryBounds) {
    const controller = new AbortController();
    operation.current = controller;
    setBusy(true);
    setFailed(false);
    setAssetPreview(null);
    const siteWindow = 'siteWindow' in bounds ? bounds.siteWindow : undefined;
    try {
      const { data, error } = await previewGuidedModuleInputHistory({
        path: { id: draftId },
        body: {
          expectedRevision: revision,
          assetId,
          inputId,
          maximumSamples: 100,
          ...bounds,
        },
        signal: controller.signal,
      });
      if (controller.signal.aborted) return;
      if (error && typeof error === 'object' && 'code' in error) {
        if (error.code === 'GUIDED_HISTORY_SITE_TIME_UNRESOLVED') {
          setAssetPreview({ kind: 'historyTimeError', message: 'guided.siteTimeUnresolved' });
          return;
        }
        if (error.code === 'GUIDED_HISTORY_SITE_ZONE_INVALID') {
          setAssetPreview({ kind: 'historyTimeError', message: 'guided.siteZoneInvalid' });
          return;
        }
      }
      if (!data) throw new Error();
      setAssetPreview({ kind: 'history', data, siteWindow });
    } catch {
      if (!controller.signal.aborted) setFailed(true);
    } finally {
      if (!controller.signal.aborted) setBusy(false);
    }
  }

  async function previewProductionDays(window: UtcWindow, quantity: string) {
    const controller = new AbortController();
    operation.current = controller;
    setBusy(true);
    setFailed(false);
    setAssetPreview(null);
    try {
      const { data, error } = await previewGuidedModuleProductionDays({
        path: { id: draftId },
        body: {
          expectedRevision: revision,
          assetId,
          ...window,
          quantity,
        },
        signal: controller.signal,
      });
      if (controller.signal.aborted) return;
      if (
        error &&
        typeof error === 'object' &&
        'code' in error &&
        error.code === 'GUIDED_PRODUCTION_DAYS_UNSUPPORTED'
      ) {
        setAssetPreview({ kind: 'unsupported', preview: 'productionDays' });
        return;
      }
      if (!data) throw new Error();
      setAssetPreview({ kind: 'productionDays', data, quantity });
    } catch {
      if (!controller.signal.aborted) setFailed(true);
    } finally {
      if (!controller.signal.aborted) setBusy(false);
    }
  }

  async function previewSurfaceCards() {
    const controller = new AbortController();
    operation.current = controller;
    setBusy(true);
    setFailed(false);
    setAssetPreview(null);
    try {
      const { data, error } = await previewGuidedModuleSurfaceCards({
        path: { id: draftId },
        body: { expectedRevision: revision, assetId },
        signal: controller.signal,
      });
      if (controller.signal.aborted) return;
      if (error && typeof error === 'object' && 'code' in error && error.code === 'GUIDED_SURFACE_CARDS_UNSUPPORTED') {
        setAssetPreview({ kind: 'unsupported', preview: 'surfaceCards' });
        return;
      }
      if (!data) throw new Error();
      setAssetPreview({ kind: 'surfaceCards', data });
    } catch {
      if (!controller.signal.aborted) setFailed(true);
    } finally {
      if (!controller.signal.aborted) setBusy(false);
    }
  }

  const historyResult = assetPreview?.kind === 'history' ? assetPreview : null;
  const history = historyResult?.data;

  // An asset with no single active source fails every read, so nothing further is offered for it.
  const sourceUnavailable = compatibility?.kind === 'sourceUnavailable';
  const wellName = matches?.find((asset) => asset.id === assetId)?.name ?? '';
  const productionDays = assetPreview?.kind === 'productionDays' ? assetPreview.data : null;
  const productionDaysQuantity = assetPreview?.kind === 'productionDays' ? assetPreview.quantity : '';

  return (
    <div className="guided-authoring-review">
      <p>{t('guided.liveIntro')}</p>
      <form
        className="guided-authoring-fields"
        onSubmit={(event) => {
          event.preventDefault();
          if (query.trim()) void search(0);
        }}
      >
        <TextField
          label={t('guided.findWell')}
          value={query}
          maxLength={120}
          disabled={busy}
          onChange={(event) => {
            setQuery(event.target.value);
            setMatches(null);
            setAssetId('');
            clearCompatibility();
            setAssetPreview(null);
            setFailed(false);
          }}
        />
        <ActionButton type="submit" label={t('guided.searchWells')} disabled={busy || !query.trim()} />
      </form>
      {matches && (
        <>
          {matches.length ? (
            <SelectField
              label={t('guided.selectWell')}
              value={assetId}
              disabled={busy}
              onChange={(event) => {
                setAssetId(event.target.value);
                void checkAsset(event.target.value);
                setAssetPreview(null);
                setFailed(false);
              }}
            >
              <option value="">{t('guided.chooseWell')}</option>
              {matches.map((asset) => (
                <option key={asset.id} value={asset.id}>
                  {[...asset.path.filter((entry) => entry.id !== asset.id).map((entry) => entry.name), asset.name].join(
                    ' / ',
                  )}
                </option>
              ))}
            </SelectField>
          ) : (
            <p>{t('guided.noWells')}</p>
          )}
          {(offset > 0 || more) && (
            <div className="guided-authoring-actions">
              {offset > 0 && (
                <ActionButton
                  label={t('guided.previousWells')}
                  disabled={busy}
                  onClick={() => void search(offset - SEARCH_PAGE_SIZE)}
                />
              )}
              {more && (
                <ActionButton
                  label={t('guided.nextWells')}
                  disabled={busy}
                  onClick={() => void search(offset + SEARCH_PAGE_SIZE)}
                />
              )}
            </div>
          )}
        </>
      )}
      {compatibility?.kind === 'checking' && <Notice>{t('guided.assetCompatibilityChecking')}</Notice>}
      {compatibility?.kind === 'error' && <Notice tone="warning">{t('guided.assetCompatibilityFailed')}</Notice>}
      {compatibility?.kind === 'sourceUnavailable' && (
        <Notice tone="warning">{t('guided.assetSourceUnavailable')}</Notice>
      )}
      {compatibility?.kind === 'noInputChecks' && <Notice>{t('guided.assetNoInputChecks')}</Notice>}
      {compatibility?.kind === 'result' && (
        <Notice>
          <p>
            {t(
              compatibility.inputs.every((input) => input.status != null && runnableStatuses.has(input.status))
                ? 'guided.assetCompatible'
                : 'guided.assetCompatibilityIncomplete',
            )}
          </p>
          <ul>
            {compatibility.inputs.map((input) => {
              const label =
                compatibilityLabels[input.status as keyof typeof compatibilityLabels] ?? 'guided.assetInputUnavailable';
              return (
                <li key={input.inputId}>
                  {input.quantity} · {t(label)}
                  {input.status !== 'Satisfied' && input.status !== 'External' && input.reasonCode && (
                    <> · {outcomeLabel(input.reasonCode).text}</>
                  )}
                  {input.status !== 'Satisfied' && input.providerMessage && (
                    <> · {t('guided.providerSaid', { message: input.providerMessage })}</>
                  )}
                  {input.reasonCode === 'EXECUTION_INPUT_UNIT_MISMATCH' && input.units && (
                    <> · {unitMismatchText(input.units.reported, input.units.declared)}</>
                  )}
                  {input.reasonCode === 'EXECUTION_INPUT_STALE' && input.ageSeconds != null && (
                    <>
                      {' '}
                      {t('guided.assetInputStale', {
                        age: formatAge(input.ageSeconds),
                        limit: input.maximumAgeSeconds ? formatAge(input.maximumAgeSeconds) : '',
                        seconds: String(input.ageSeconds),
                      })}
                    </>
                  )}
                </li>
              );
            })}
          </ul>
        </Notice>
      )}
      {(compatibility?.kind === 'error' ||
        compatibility?.kind === 'noInputChecks' ||
        (compatibility?.kind === 'result' && compatibility.inputs.some((input) => input.status === 'Unavailable'))) && (
        <ActionButton label={t('guided.recheckAsset')} disabled={busy} onClick={() => void checkAsset(assetId)} />
      )}
      <ActionButton
        label={t('guided.runLive')}
        disabled={busy || !assetId || sourceUnavailable}
        onClick={() => void preview()}
      />
      {assetId && !sourceUnavailable && (
        <CollapsibleSection title={t('guided.exploreTitle')} hint={t('guided.exploreHint')} quiet>
          <GuidedQuantityDiscovery
            key={`${draftId}:${revision}:${assetId}`}
            {...{ draftId, revision, assetId, inputs, busy }}
            onHistory={(inputId, bounds) => void previewHistory(inputId, bounds)}
            onDaily={(window, quantity) => void previewProductionDays(window, quantity)}
            onChange={() => {
              setAssetPreview(null);
              setFailed(false);
            }}
          />
          <div className="guided-authoring-actions">
            <ActionButton
              label={t('guided.readSurfaceCards')}
              disabled={busy}
              onClick={() => void previewSurfaceCards()}
            />
          </div>
        </CollapsibleSection>
      )}
      {assetPreview?.kind === 'historyTimeError' && <Notice tone="error">{t(assetPreview.message)}</Notice>}
      {historyResult && history && (
        <div aria-live="polite">
          <p>
            {history.quantity} ·{' '}
            {historyResult.siteWindow ? (
              t('guided.historySiteResult', {
                local: historyResult.siteWindow.endLocal.replace('T', ' '),
                zone: historyResult.siteWindow.timeZoneId,
              })
            ) : (
              <>
                {formatTimestamp(history.startUtc)} – {formatTimestamp(history.endUtc)}
              </>
            )}
          </p>
          {historyResult.siteWindow && history.startUtc && history.endUtc && (
            <p>
              {t('guided.historyUtcBounds')} <time dateTime={history.startUtc}>{history.startUtc}</time> –{' '}
              <time dateTime={history.endUtc}>{history.endUtc}</time>
            </p>
          )}
          {history.truncated && <Notice tone="warning">{t('guided.historyTruncated')}</Notice>}
          {history.samples?.length ? (
            <ul>
              {history.samples.map((sample, index) => (
                <li key={index}>
                  {historyResult.siteWindow && sample.timestampUtc ? (
                    <time dateTime={sample.timestampUtc}>{sample.timestampUtc}</time>
                  ) : (
                    formatTimestamp(sample.timestampUtc)
                  )}{' '}
                  · {sample.value} {sample.unit} · {sample.quality}
                </li>
              ))}
            </ul>
          ) : (
            <p>{t('guided.historyEmpty')}</p>
          )}
        </div>
      )}
      {productionDays && (
        <div aria-live="polite">
          <p>
            {t('guided.productionDaysTitle')} · {productionDaysQuantity}
          </p>
          {productionDays.days?.length ? (
            <ul>
              {productionDays.days.map((day) => (
                <li key={day.start}>
                  <time dateTime={day.start}>{day.start}</time> – <time dateTime={day.end}>{day.end}</time>
                  {' · '}
                  {day.value == null ? t('guided.unavailable') : day.value + ' ' + (productionDays.unit ?? '')}
                </li>
              ))}
            </ul>
          ) : (
            <p>{t('guided.productionDaysEmpty')}</p>
          )}
          <p>
            {t('guided.previewRetrieved')} {formatTimestamp(productionDays.retrievedAtUtc)}
          </p>
        </div>
      )}
      {assetPreview?.kind === 'unsupported' && (
        <Notice tone="info">
          {assetPreview.preview === 'productionDays'
            ? t('guided.productionDaysUnsupported')
            : t('guided.surfaceCardsUnsupported')}
        </Notice>
      )}
      {assetPreview?.kind === 'surfaceCards' && <GuidedSurfaceCardsPreview preview={assetPreview.data} />}
      {failed && <Notice tone="error">{t('guided.liveError')}</Notice>}
      {assetPreview?.kind === 'rules' && (
        <LiveRulesResult data={assetPreview.data} well={assetPreview.well} inputs={inputs} onSave={onSaveScenario} />
      )}
    </div>
  );
}

/** What the saved rules decided on a well's live readings, with each reading and why. Nothing is written back. */
function LiveRulesResult({
  data,
  well,
  inputs,
  onSave,
}: {
  data: GuidedRulesLivePreviewResponse;
  well: string;
  inputs: readonly { id: string; quantity: string; name: string }[];
  onSave: (scenario: Scenario) => void;
}) {
  const result = data.result;
  const proposal = result?.proposal ?? null;
  const readings = data.readings ?? [];
  const asOf = readings
    .map((reading) => reading.timestampUtc ?? '')
    .sort()
    .at(-1);
  const values = inputs.flatMap((input) => {
    const reading = readings.find((item) => item.inputId === input.id);
    return reading?.value == null ? [] : [{ name: input.name, value: reading.value }];
  });
  const date = (asOf || new Date().toISOString()).slice(0, 10);
  // Which reading stopped the preview, and what its provider said about it (gap 42), so the cause shows on screen.
  const stoppedAt = data.failureInputId
    ? (inputs.find((input) => input.id === data.failureInputId)?.name ?? data.failureInputId)
    : undefined;
  return (
    <Notice tone={data.failureCode ? 'warning' : 'info'}>
      {asOf && <p>{t('guided.liveAsOf', { time: formatTimestamp(asOf), well })}</p>}
      <p>
        {data.failureCode
          ? outcomeLabel(data.failureCode).text
          : result?.outcomeCode === 'NO_RULE_MATCHED'
            ? t('flow.testNoRule')
            : result?.decisions?.length
              ? t('flow.testDecisions')
              : result?.outcomeCode}
      </p>
      {data.failureCode && stoppedAt && <p>{t('guided.liveStoppedAt', { input: stoppedAt })}</p>}
      {data.failureCode && data.failureProviderMessage && (
        <p>{t('guided.providerSaid', { message: data.failureProviderMessage })}</p>
      )}
      {data.failureCode === 'EXECUTION_INPUT_UNIT_MISMATCH' && data.failureUnits && (
        <p>{unitMismatchText(data.failureUnits.reported, data.failureUnits.declared)}</p>
      )}
      <DecisionResults decisions={result?.decisions} />
      {proposal && (
        <p>
          <strong>{proposal.setpoint}</strong>
          {' → ' + proposal.suggestedValue + (proposal.unit ? ' ' + proposal.unit : '')}
          {proposal.limited && ' (' + t('flow.testLimited') + ' ' + proposal.requestedValue + ')'}
          {' — ' + proposal.reason}
        </p>
      )}
      {result && !proposal && !result.decisions?.length && result.outcomeCode !== 'NO_RULE_MATCHED' && (
        <p>{t('flow.liveNoChange')}</p>
      )}
      <ul>
        {data.readings?.map((reading) => (
          <li key={reading.inputId}>
            {reading.quantity} · {reading.value == null ? t('guided.unavailable') : reading.value + ' ' + reading.unit}
            {' · '}
            {reading.quality} {' · '}
            {formatTimestamp(reading.timestampUtc)}
            {reading.history && (
              <small>
                {' · '}
                {historySummary(reading.history)}
                {' · '}
                {formatTimestamp(reading.history.windowStartUtc)} – {formatTimestamp(reading.history.windowEndUtc)}
              </small>
            )}
          </li>
        ))}
      </ul>
      {(result?.calculations ?? []).length > 0 && (
        <p>{(result?.calculations ?? []).map((item) => item.name + ' = ' + item.value).join(', ')}</p>
      )}
      <ConditionsLine conditions={result?.conditions} />
      {result && !data.failureCode && (
        <>
          <p>{t('guided.saveScenarioHint')}</p>
          {values.length < inputs.length && <Notice tone="warning">{t('guided.saveScenarioPartial')}</Notice>}
          <ActionButton
            label={t('guided.saveScenario')}
            onClick={() =>
              onSave({
                name: t('guided.scenarioCaptured', { well, date }),
                values,
                settings: [],
                expectedOutcome: result.outcomeCode === 'NO_RULE_MATCHED' ? 'NONE' : (result.outcomeCode ?? 'NONE'),
                ...(result.decisions?.length ? { expectedDecisions: decisionChecksOf(result.decisions) } : {}),
              })
            }
          />
        </>
      )}
    </Notice>
  );
}
