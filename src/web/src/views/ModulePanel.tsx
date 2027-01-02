import { ContextLink } from '../components/ContextLink';
import { hashFor } from '../routing';
import { CloseButton } from '../components/CloseButton';
import type { ConfiguredLogicResponse, LogicModuleResponse } from '../api/generated/v1/types.gen';
import { SelectField } from '../components/FormFields';
import { CollapsibleSection, DetailSection } from '../components/Section';
import { t } from '../localization';
import { moduleVersionLabel } from '../components/moduleNames';
import { describeModule } from './moduleSummary';
import { ModuleApprovalControls } from './ModuleApprovalControls';
import { ModulePackageState } from './ModulePackageState';
import './logicSummary.css';
import { moduleStateDetail } from './moduleApproval';

export function ModulePanel({ module, configurations, onClose, canManage = false, onChanged = async () => {}, versions = [], onSelectVersion }: {
  module: LogicModuleResponse;
  configurations?: readonly ConfiguredLogicResponse[];
  onClose: () => void;
  canManage?: boolean;
  onChanged?: () => Promise<void>;
  versions?: readonly LogicModuleResponse[];
  onSelectVersion?: (id: string) => void;
}) {
  const summary = describeModule(module);
  const usedBy = (configurations ?? []).filter(item => item.id && item.revisions?.some(revision =>
    revision.moduleId === module.moduleId)).sort((a, b) => (a.name ?? '').localeCompare(b.name ?? ''));
  return (
    <section className="module-panel" role="region" aria-label={t('modulePanel.label', { name: module.displayName ?? '—' })}>
      <div className="module-panel-header">
        <div>
          <h3>{module.displayName}</h3>
          <p>{moduleVersionLabel(module.version)}</p>
        </div>
        <CloseButton onClick={onClose} />
      </div>
      {versions.length > 1 && onSelectVersion && <SelectField label={t('moduleGroup.version')} helper={t('moduleGroup.versionHint')}
        value={module.id ?? ''} onChange={event => onSelectVersion(event.target.value)}>
        {versions.map(version => <option key={version.id} value={version.id ?? ''}>
          {moduleVersionLabel(version.version)} · {moduleStateDetail(version)}
        </option>)}
      </SelectField>}
      <p className="logic-status-sentence">{summary.sentence}</p>
      {module.runtime === 'Python' && <p>{t('moduleUpload.pythonUnavailable')}</p>}
      <ModuleApprovalControls key={module.id} module={module} canManage={canManage} onChanged={onChanged} />
      {summary.needs.length > 0 && <DetailSection title={t('modulePanel.needs')}>
        <ul>{summary.needs.map(line => <li key={line}>{line}</li>)}</ul>
      </DetailSection>}
      <p>{summary.declaresCommands ? t('modulePanel.commands') : t('modulePanel.noCommands')}</p>
      {configurations && <DetailSection title={t('modulePanel.usedBy')}>
        {usedBy.length === 0 ? <p>{t('modulePanel.unused')}</p>
          : <ul>{usedBy.map(item => <li key={item.id}>
            <ContextLink appearance="record" href={hashFor('logic', item.id)} label={item.name ?? '—'} />
          </li>)}</ul>}
      </DetailSection>}
      <ModulePackageState module={module} />
      <CollapsibleSection title={t('modulePanel.technical')} quiet>
        <p>{t('moduleUpload.identity')} <code>{module.packageSha256 ?? '—'}</code></p>
        {module.runtime !== 'Python' && <p>{t('moduleUpload.readiness')}</p>}
      </CollapsibleSection>
    </section>
  );
}
