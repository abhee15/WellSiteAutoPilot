import { useEffect, useState } from 'react';
import { listGuidedModuleSamples, startGuidedModuleSample } from '../api/generated/v1';
import type { GuidedModuleSampleResponse } from '../api/generated/v1';
import { ActionButton } from '../components/ActionButton';
import { DataTable } from '../components/DataTable';
import { Notice } from '../components/Notice';
import { Section } from '../components/Section';
import { t } from '../localization';
import { hashFor } from '../routing';
import './authoringSamples.css';

const items = (values: readonly string[] | null | undefined) => (
  <ul className="authoring-sample-list">
    {(values ?? []).map((value) => (
      <li key={value}>{value}</li>
    ))}
  </ul>
);

/**
 * Working example modules to start from. Starting one makes the author's own draft of it, so the example stays
 * untouched and can be started again. Without any samples (or if they cannot be loaded) nothing is shown.
 */
export function AuthoringSamples({ providerName }: { providerName: (adapterKey: string | undefined) => string }) {
  const [samples, setSamples] = useState<GuidedModuleSampleResponse[]>([]);
  const [startingId, setStartingId] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    const controller = new AbortController();
    void listGuidedModuleSamples({ signal: controller.signal })
      .then(({ data }) => {
        if (data && !controller.signal.aborted) setSamples(data);
      })
      .catch(() => undefined);
    return () => controller.abort();
  }, []);

  const start = async (sample: GuidedModuleSampleResponse) => {
    setStartingId(sample.id ?? '');
    setFailed(false);
    try {
      const { data } = await startGuidedModuleSample({ path: { sampleId: sample.id ?? '' } });
      if (data?.id) {
        window.location.hash = hashFor('authoring', `draft:${data.id}`);
        return;
      }
      setFailed(true);
    } catch {
      setFailed(true);
    }
    setStartingId(null);
  };

  if (samples.length === 0) return null;
  return (
    <Section title={t('flow.samplesTitle')} hint={t('flow.samplesHint')}>
      {failed && <Notice tone="error">{t('flow.sampleStartFailed')}</Notice>}
      <DataTable label={t('flow.samplesTitle')}>
        <thead>
          <tr>
            <th scope="col">{t('flow.sampleColName')}</th>
            <th scope="col">{t('flow.draftColProvider')}</th>
            <th scope="col">{t('flow.sampleColShows')}</th>
            <th scope="col">{t('flow.sampleColLimits')}</th>
            <th scope="col">{t('flow.draftColActions')}</th>
          </tr>
        </thead>
        <tbody>
          {samples.map((sample) => (
            <tr key={sample.id}>
              <th scope="row">
                {sample.title}
                <p className="ui-section-hint">{sample.summary}</p>
              </th>
              <td>{providerName(sample.adapterKey ?? undefined)}</td>
              <td>{items(sample.showcases)}</td>
              <td>{items(sample.limitations)}</td>
              <td>
                <ActionButton
                  label={t('flow.useSample')}
                  aria-label={t('flow.useSampleNamed', { name: sample.title ?? '' })}
                  variant="primary"
                  disabled={startingId !== null}
                  onClick={() => void start(sample)}
                />
              </td>
            </tr>
          ))}
        </tbody>
      </DataTable>
    </Section>
  );
}
