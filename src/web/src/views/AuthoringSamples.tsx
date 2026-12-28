import { useEffect, useRef, useState } from 'react';
import type { RefObject } from 'react';
import { listGuidedModuleProviders, listGuidedModuleSamples, startGuidedModuleSample } from '../api/generated/v1';
import type { GuidedModuleSampleResponse, GuidedProviderResponse } from '../api/generated/v1';
import { ActionButton } from '../components/ActionButton';
import { HelpText } from '../components/HelpText';
import { PanelLoading } from '../components/LoadingIndicator';
import { Notice } from '../components/Notice';
import { CollapsibleSection } from '../components/Section';
import { EmptyState, PanelHeader } from '../components/common';
import { t } from '../localization';
import { hashFor } from '../routing';
import { SetpointFields } from './AuthoringSetpointFields';
import { setpointQuantity } from './contractManifest';
import './authoringSamples.css';

const openDraft = (id: string) => {
  window.location.hash = hashFor('authoring', `draft:${id}`);
};

const items = (values: readonly string[] | null | undefined) => (
  <ul className="authoring-sample-list">
    {(values ?? []).map((value) => (
      <li key={value}>{value}</li>
    ))}
  </ul>
);

/** The addressable starter-kit page. Provider names are presentation data; samples still work if that lookup fails. */
export function AuthoringStarterKits() {
  const [providers, setProviders] = useState<GuidedProviderResponse[]>([]);

  useEffect(() => {
    const controller = new AbortController();
    void listGuidedModuleProviders({ signal: controller.signal })
      .then(({ data }) => {
        if (data && !controller.signal.aborted) setProviders(data);
      })
      .catch(() => undefined);
    return () => controller.abort();
  }, []);

  const providerName = (adapterKey: string | undefined) =>
    providers.find((provider) => provider.adapterKey === adapterKey)?.displayName ?? adapterKey ?? '—';

  return <AuthoringSamples providerName={providerName} />;
}

/** One setpoint a sample reads, as the author is filling it in: its name, and where their controller keeps it. */
type SetpointChoice = {
  inputId: string;
  name: string;
  group: string;
  ordinal: string;
  elementId: string;
  unit: string;
};

const choicesOf = (sample: GuidedModuleSampleResponse): SetpointChoice[] =>
  (sample.setpoints ?? []).map((setpoint) => ({
    inputId: setpoint.inputId ?? '',
    name: setpoint.name ?? '',
    group: setpoint.group ?? '',
    ordinal: setpoint.ordinal == null ? '' : String(setpoint.ordinal),
    elementId: setpoint.elementId ?? '',
    unit: setpoint.unit ?? '',
  }));

const choiceIsComplete = (choice: SetpointChoice) =>
  setpointQuantity(choice.group, choice.ordinal, choice.elementId) !== null && choice.unit.trim() !== '';

/**
 * Working example modules to start from. Starting one makes the author's own draft of it, so the example stays
 * untouched and can be started again. A sample is written for one controller, so when it reads setpoints the author
 * first says where their controller keeps each one (prefilled with the sample's suggestion); the new draft reads them
 * from there.
 */
export function AuthoringSamples({ providerName }: { providerName: (adapterKey: string | undefined) => string }) {
  const [samples, setSamples] = useState<GuidedModuleSampleResponse[] | null>(null);
  const [loadFailed, setLoadFailed] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const [startingId, setStartingId] = useState<string | null>(null);
  const [startFailed, setStartFailed] = useState(false);
  const [setup, setSetup] = useState<{ sampleId: string; choices: SetpointChoice[] } | null>(null);
  const setupForm = useRef<HTMLFormElement>(null);

  // Opening the setpoint step moves focus to its first field, so a keyboard or screen reader user lands on the question.
  const openSampleId = setup?.sampleId;
  useEffect(() => {
    if (openSampleId) setupForm.current?.querySelector('input')?.focus();
  }, [openSampleId]);

  useEffect(() => {
    const controller = new AbortController();
    void listGuidedModuleSamples({ signal: controller.signal })
      .then(({ data }) => {
        if (controller.signal.aborted) return;
        if (data) setSamples(data);
        else setLoadFailed(true);
      })
      .catch(() => {
        if (!controller.signal.aborted) setLoadFailed(true);
      });
    return () => controller.abort();
  }, [attempt]);

  const start = async (sample: GuidedModuleSampleResponse, choices?: SetpointChoice[]) => {
    setStartingId(sample.id ?? '');
    setStartFailed(false);
    try {
      const { data } = await startGuidedModuleSample({
        path: { sampleId: sample.id ?? '' },
        ...(choices && {
          body: {
            setpoints: choices.map((choice) => ({
              inputId: choice.inputId,
              group: choice.group,
              ordinal: choice.ordinal === '' ? null : Number(choice.ordinal),
              elementId: choice.elementId,
              unit: choice.unit.trim(),
            })),
          },
        }),
      });
      if (data?.id) {
        openDraft(data.id);
        return;
      }
      setStartFailed(true);
    } catch {
      setStartFailed(true);
    }
    setStartingId(null);
  };

  return (
    <section className="panel" aria-label={t('flow.samplesTitle')}>
      <PanelHeader title={t('flow.samplesTitle')} />
      <p className="authoring-samples-hint">{t('flow.samplesHint')}</p>
      {loadFailed && (
        <>
          <Notice tone="error">{t('flow.samplesFailed')}</Notice>
          <ActionButton
            label={t('flow.samplesRetry')}
            onClick={() => {
              setLoadFailed(false);
              setSamples(null);
              setAttempt((value) => value + 1);
            }}
          />
        </>
      )}
      {!loadFailed && samples === null && <PanelLoading label={t('flow.samplesLoading')} />}
      {samples?.length === 0 && <EmptyState>{t('flow.samplesEmpty')}</EmptyState>}
      {startFailed && <Notice tone="error">{t('flow.sampleStartFailed')}</Notice>}
      {samples && samples.length > 0 && (
        <ul className="authoring-sample-grid" aria-label={t('flow.samplesTitle')}>
          {samples.map((sample) => (
            <li key={sample.id} className="authoring-sample-card">
              <header className="authoring-sample-head">
                <div className="authoring-sample-id">
                  <h3 className="authoring-sample-title">{sample.title}</h3>
                  <span className="authoring-sample-provider">{providerName(sample.adapterKey ?? undefined)}</span>
                </div>
                <ActionButton
                  label={t('flow.useSample')}
                  aria-label={t('flow.useSampleNamed', { name: sample.title ?? '' })}
                  variant="primary"
                  disabled={startingId !== null || setup !== null}
                  onClick={() => {
                    const choices = choicesOf(sample);
                    if (choices.length > 0) setSetup({ sampleId: sample.id ?? '', choices });
                    else void start(sample);
                  }}
                />
              </header>
              <p className="authoring-sample-summary">{sample.summary}</p>
              {setup && setup.sampleId === sample.id && (
                <SampleSetpoints
                  formRef={setupForm}
                  choices={setup.choices}
                  starting={startingId !== null}
                  onChange={(choices) => setSetup({ ...setup, choices })}
                  onStart={() => void start(sample, setup.choices)}
                  onCancel={() => setSetup(null)}
                />
              )}
              <CollapsibleSection title={t('flow.sampleMore')}>
                <div className="authoring-sample-columns">
                  <div>
                    <h4 className="authoring-sample-label">{t('flow.sampleColShows')}</h4>
                    {items(sample.showcases)}
                  </div>
                  <div>
                    <h4 className="authoring-sample-label">{t('flow.sampleColLimits')}</h4>
                    {items(sample.limitations)}
                  </div>
                </div>
              </CollapsibleSection>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

/** The setpoint step of starting a sample: each setpoint it reads, with the group, ordinal, element and unit to read it from. */
function SampleSetpoints({
  formRef,
  choices,
  starting,
  onChange,
  onStart,
  onCancel,
}: {
  formRef: RefObject<HTMLFormElement | null>;
  choices: SetpointChoice[];
  starting: boolean;
  onChange: (choices: SetpointChoice[]) => void;
  onStart: () => void;
  onCancel: () => void;
}) {
  const complete = choices.every(choiceIsComplete);
  const change = (index: number, part: Partial<SetpointChoice>) =>
    onChange(choices.map((choice, at) => (at === index ? { ...choice, ...part } : choice)));
  return (
    <form
      ref={formRef}
      className="authoring-sample-setup"
      aria-label={t('flow.sampleSetpointsTitle')}
      onSubmit={(event) => {
        event.preventDefault();
        if (complete && !starting) onStart();
      }}
    >
      <h4 className="authoring-sample-label">{t('flow.sampleSetpointsTitle')}</h4>
      <p className="authoring-sample-summary">{t('flow.sampleSetpointsHint')}</p>
      {choices.map((choice, index) => (
        <fieldset key={choice.inputId} className="authoring-sample-setpoint" disabled={starting}>
          <legend className="authoring-sample-label">{choice.name}</legend>
          <SetpointFields
            group={choice.group}
            ordinal={choice.ordinal}
            elementId={choice.elementId}
            unit={choice.unit}
            onGroup={(group) => change(index, { group })}
            onOrdinal={(ordinal) => change(index, { ordinal })}
            onElement={(elementId) => change(index, { elementId })}
            onUnit={(unit) => change(index, { unit })}
          />
        </fieldset>
      ))}
      {!complete && <HelpText id="authoring-sample-setpoints-blocker">{t('flow.sampleSetpointsIncomplete')}</HelpText>}
      <div className="authoring-sample-actions">
        <ActionButton label={t('flow.sampleSetpointsCancel')} disabled={starting} onClick={onCancel} />
        <ActionButton
          type="submit"
          variant="primary"
          label={t('flow.sampleSetpointsStart')}
          disabled={!complete}
          busy={starting}
          aria-describedby={complete ? undefined : 'authoring-sample-setpoints-blocker'}
        />
      </div>
    </form>
  );
}
