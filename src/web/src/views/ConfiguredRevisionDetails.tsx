import type { AssetResponse, ConfiguredLogicRevisionResponse } from '../api/generated/v1/types.gen';
import { t } from '../localization';
import { formatTimestamp } from '../format';
import type { OwnerGroup } from './assetHierarchy';
import { assetIdentityLabel } from './runContext';
import { describeSettings } from './revisionSettings';
import { describeRevisionBindings } from './revisionBindings';
import { scheduleText } from './logicSummary';
import { CollapsibleSection } from '../components/Section';
import { DataTable } from '../components/DataTable';
import '../components/detailFacts.css';
import { moduleVersionLabel, useModuleName } from '../components/moduleNames';
import { useProviderName } from '../components/providerNames';

/**
 * Read-only, module-driven settings. No assumption about parameter count, shape or provider. Targets and inputs read as
 * the module names them; the ids, roles, providers and full asset identities behind them are under Technical details.
 */
export function ConfiguredRevisionDetails({
  revision,
  assets,
  owners = [],
}: {
  revision: ConfiguredLogicRevisionResponse;
  assets: readonly AssetResponse[];
  owners?: readonly OwnerGroup[];
}) {
  const moduleName = useModuleName();
  const providerName = useProviderName();
  const lines = describeSettings(revision.parametersJson, revision.moduleManifestJson) ?? [];
  const identity = (id?: string) => assetIdentityLabel(id, assets, owners);
  const { targets, showRoles, inputs } = describeRevisionBindings(revision, assets, owners);
  return (
    <div className="configured-revision-details">
      <dl className="detail-facts" aria-label={revision.view ? t('setup.revisionSettings') : undefined}>
        <div>
          <dt>{t('configured.module')}</dt>
          <dd>
            {moduleName(revision.moduleId)} {moduleVersionLabel(revision.moduleVersion)}
          </dd>
        </div>
        <div>
          <dt>{t('logicDetail.mode')}</dt>
          <dd>
            {revision.mode === 'Shadow'
              ? t('logicDetail.shadowMode')
              : revision.mode === 'Recommendation'
                ? t('logicDetail.recommendationMode')
                : t('logicDetail.autonomousMode')}
          </dd>
        </div>
        <div>
          <dt>{t('configured.schedule')}</dt>
          <dd>{scheduleText(revision.schedule)}</dd>
        </div>
        {revision.view && (
          <div>
            <dt>{t('setup.targetView')}</dt>
            <dd>
              {t('setup.viewSnapshot', {
                revision: revision.view.revision ?? 0,
                count:
                  revision.assetBindings?.filter((b) => b.role?.toLowerCase() === revision.view?.role?.toLowerCase())
                    .length ?? 0,
              })}
            </dd>
          </div>
        )}
      </dl>
      <p className="logic-detail-note">
        {t(
          revision.mode === 'Shadow'
            ? 'logicDetail.shadowModeHint'
            : revision.mode === 'Recommendation'
              ? 'logicDetail.recommendationModeHint'
              : 'logicDetail.autonomousModeHint',
        )}
      </p>
      <CollapsibleSection title={t('logicDetail.parameters', { count: lines.length })} open={lines.length <= 6}>
        {lines.length === 0 ? (
          <p>{t('logicDetail.noParameters')}</p>
        ) : (
          <dl className="revision-settings" aria-label={!revision.view ? t('setup.revisionSettings') : undefined}>
            {lines.map((line, index) => (
              <div key={index}>
                <dt>{line.label}</dt>
                <dd className="parameter-value">{line.value}</dd>
              </div>
            ))}
          </dl>
        )}
      </CollapsibleSection>
      <CollapsibleSection title={t('logicDetail.targets', { count: targets.length })} open={targets.length <= 6}>
        {targets.length === 0 ? (
          <p>{t('logicDetail.noTargets')}</p>
        ) : (
          <ul className="configured-binding-list" aria-label={t('logicDetail.targetsList')}>
            {targets.map((target, index) => (
              <li key={index}>
                {showRoles && <span className="configured-binding-role">{target.role} · </span>}
                {target.label}
                {describeSettings(target.parameterOverridesJson, revision.moduleManifestJson)?.map((line, i) => (
                  <p className="parameter-value" key={i}>
                    {line.label}: {line.value}
                  </p>
                ))}
              </li>
            ))}
          </ul>
        )}
      </CollapsibleSection>
      <CollapsibleSection title={t('logicDetail.inputs', { count: inputs.length })} open={inputs.length <= 6}>
        {inputs.length === 0 ? (
          <p>{t('logicDetail.noInputs')}</p>
        ) : (
          <ul className="configured-binding-list" aria-label={t('logicDetail.inputsList')}>
            {inputs.map((input) => (
              <li key={input.id}>
                <span className="configured-binding-name">{input.name}</span>
                {(input.facts.length > 0 || input.optional || input.providers.length > 0) && (
                  <p className="configured-binding-meta">
                    {[
                      ...input.facts,
                      input.optional && t('flow.inputOptional'),
                      input.providers.length > 0 &&
                        t('logicDetail.inputProvider', { provider: input.providers.map(providerName).join(', ') }),
                    ]
                      .filter(Boolean)
                      .join(' · ')}
                  </p>
                )}
                {input.unboundTargets.length > 0 && (
                  <p className="configured-binding-meta">
                    {t('logicDetail.inputUnbound', { assets: input.unboundTargets.join(', ') })}
                  </p>
                )}
              </li>
            ))}
          </ul>
        )}
      </CollapsibleSection>
      <CollapsibleSection title={t('assetDetail.technical')} quiet>
        <dl className="detail-facts">
          <div>
            <dt>{t('logicDetail.revisionId')}</dt>
            <dd>
              <code>{revision.id}</code>
            </dd>
          </div>
          <div>
            <dt>{t('logicDetail.created')}</dt>
            <dd>{formatTimestamp(revision.createdAtUtc)}</dd>
          </div>
        </dl>
        {(revision.assetBindings?.length ?? 0) > 0 && (
          <DataTable variant="embedded" label={t('logicDetail.targetBindings')}>
            <thead>
              <tr>
                <th scope="col">{t('logicDetail.colRole')}</th>
                <th scope="col">{t('logicDetail.colAsset')}</th>
              </tr>
            </thead>
            <tbody>
              {revision.assetBindings?.map((binding, index) => (
                <tr key={index}>
                  <td>
                    <code>{binding.role}</code>
                  </td>
                  <td>{identity(binding.assetId)}</td>
                </tr>
              ))}
            </tbody>
          </DataTable>
        )}
        {(revision.dataBindings?.length ?? 0) > 0 && (
          <DataTable variant="embedded" label={t('logicDetail.inputBindings')}>
            <thead>
              <tr>
                <th scope="col">{t('logicDetail.colInputId')}</th>
                <th scope="col">{t('logicDetail.colAsset')}</th>
                <th scope="col">{t('logicDetail.colProvider')}</th>
                <th scope="col">{t('logicDetail.colProviderAsset')}</th>
              </tr>
            </thead>
            <tbody>
              {revision.dataBindings?.map((binding, index) => (
                <tr key={index}>
                  <td>
                    <code>{binding.requirementId}</code>
                  </td>
                  <td>{identity(binding.assetId)}</td>
                  <td>
                    <code>{binding.providerId}</code>
                  </td>
                  <td>
                    <code>{binding.providerAssetExternalId}</code>
                  </td>
                </tr>
              ))}
            </tbody>
          </DataTable>
        )}
      </CollapsibleSection>
    </div>
  );
}
