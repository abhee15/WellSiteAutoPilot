import { ContextLink } from '../components/ContextLink';
import { CollapsibleSection } from '../components/Section';
import { EmptyState } from '../components/common';
import { ArrowDown, ArrowUp, X } from 'lucide-react';
import { useRef, useState } from 'react';
import { t } from '../localization';
import { ActionButton } from '../components/ActionButton';
import { CheckboxField, FormActions, SelectField } from '../components/FormFields';
import { Notice } from '../components/Notice';
import { assetWords, ConnectionsError, importFromConnection, previewImport } from './connections';
import type { Adapter, Connection, ImportGroup, ImportPreview, ImportResult, ImportSelection, ImportHierarchy } from './connections';

const renderBudget = 400;

function importError(error: unknown): string {
  if (!(error instanceof ConnectionsError)) return t('connections.errUncertain');
  switch (error.kind) {
    case 'needsAllAssets': return t('connections.importNeedsAllAssets');
    case 'planChanged': return t('connections.importPlanChanged');
    case 'importNotAllowed': return t('connections.importNotAllowed');
    case 'incomplete': return t('connections.importIncomplete', { detail: error.detail ?? '' });
    case 'invalidLevels': return t('connections.importLevelsInvalid');
    case 'tooLarge': return t('connections.errTooLarge', { detail: error.detail ?? '' });
    case 'importTooLarge': return error.detail ?? t('connections.importTooLarge');
    case 'snapshotExpired': return t('connections.errSnapshotExpired');
    case 'disabled': return t('connections.errDisabled');
    case 'accessDenied': return t('connections.errDenied');
    case 'notFound': return t('connections.errNotFound');
    case 'gatewayUnavailable': return t('connections.errGateway');
    default: return t('connections.errUncertain');
  }
}

/** Choose how discovered objects are grouped, review exactly what would be created, then import it. */
export function ConnectionImport({ connection, adapter, selection = null, selectedCount = null, totalCount = null, hierarchy = null, disabled = false, onBusyChange }: {
  connection: Connection; adapter: Adapter;
  /** The part of what was found that the person chose; null means discovery or selection is not ready for review. */
  selection?: ImportSelection | null; selectedCount?: number | null; totalCount?: number | null;
  hierarchy?: ImportHierarchy | null; disabled?: boolean; onBusyChange?: (busy: boolean) => void;
}) {
  const fields = adapter.groupingFields;
  const label = (key: string) => fields.find(field => field.key === key)?.label ?? key;
  const recommended = ['assetName', 'wellType', 'deviceType'];
  const has = (keys: string[]) => keys.every(key => fields.some(field => field.key === key));
  const presets = [
    ...(has(recommended) ? [{ key: 'recommended', label: t('hierarchy.recommended'), levels: recommended }] : []),
    ...(has(['assetName']) ? [{ key: 'asset', label: t('hierarchy.byAsset'), levels: ['assetName'] }] : []),
    ...(has(['wellType', 'deviceType']) ? [{ key: 'device', label: t('hierarchy.byDevice'), levels: ['wellType', 'deviceType'] }] : []),
    { key: 'flat', label: t('hierarchy.flat'), levels: [] },
  ];
  const [savedLevels, setSavedLevels] = useState<string[] | null>(() => hierarchy?.status === 'Saved' ? hierarchy.levels : null);
  const [levels, setLevels] = useState<string[]>(() => savedLevels ?? presets[0].levels);
  const [adoptExistingHierarchy, setAdoptExistingHierarchy] = useState(false);
  const legacy = hierarchy?.status === 'Legacy' && savedLevels === null;
  const [nextLevel, setNextLevel] = useState('');
  const pending = useRef(false);
  const [reviewed, setReviewed] = useState<{ plan: ImportPreview; key: string } | null>(null);
  const [result, setResult] = useState<ImportResult | null>(null);
  const [busy, setBusy] = useState<'review' | 'import' | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [confirming, setConfirming] = useState(false);
  const unused = fields.filter(field => !levels.includes(field.key));
  // A review belongs to the selection it was made for; choosing something else makes it stale.
  const selectionKey = JSON.stringify([selection, levels, connection.revision, adoptExistingHierarchy]);
  const ready = !disabled && selection !== null && selectedCount !== null && selectedCount > 0 && selectedCount <= 5000;
  const preview = reviewed && reviewed.key === selectionKey ? reviewed.plan : null;
  const setPreview = (plan: ImportPreview | null) => setReviewed(plan ? { plan, key: selectionKey } : null);

  const chosenSelection = selection && legacy && adoptExistingHierarchy ? { ...selection, adoptExistingHierarchy: true } : selection;

  const changeLevels = (next: string[]) => {
    if (savedLevels !== null) return;
    setLevels(next); setNextLevel(''); setPreview(null); setResult(null); setConfirming(false); setError(null);
  };
  const move = (index: number, by: number) => {
    const next = [...levels];
    [next[index], next[index + by]] = [next[index + by], next[index]];
    changeLevels(next);
  };

  const review = async () => {
    if (!ready || pending.current) return;
    pending.current = true; onBusyChange?.(true);
    setBusy('review'); setError(null); setResult(null); setConfirming(false);
    try { setPreview(await previewImport(connection, levels, chosenSelection)); } catch (caught) {
      setPreview(null); setError(importError(caught));
    } finally { pending.current = false; setBusy(null); onBusyChange?.(false); }
  };

  const apply = async () => {
    if (!preview || !ready || pending.current) return;
    pending.current = true; onBusyChange?.(true);
    setBusy('import'); setError(null);
    try {
      setResult(await importFromConnection(connection, levels, preview.fingerprint, chosenSelection));
      setSavedLevels([...levels]);
      setPreview(null); setConfirming(false);
    } catch (caught) {
      setError(importError(caught)); setConfirming(false);
      // The source or the Assets moved on: the reviewed plan no longer applies, so it is not left on screen.
      if (caught instanceof ConnectionsError && (caught.kind === 'planChanged' || caught.kind === 'snapshotExpired')) setPreview(null);
    } finally { pending.current = false; setBusy(null); onBusyChange?.(false); }
  };

  return (
    <section className="connection-import" aria-label={t('connections.importHeading')}>
      <p className="connection-step">{t('connections.stageImport')}</p>
      <h3>{t('connections.importHeading')}</h3>
      <p className="connection-help">{t('connections.importDestination', { name: connection.name })}</p>
      <p className="connection-help">{t('connections.importHelp')}</p>
      {selection && selectedCount !== null && totalCount !== null && (
        <Notice>
          {selectedCount === totalCount
            ? t('connections.importSelectedAll', { total: totalCount })
            : t('connections.importSelected', { count: selectedCount, total: totalCount })}
        </Notice>
      )}
      <section className="hierarchy-builder" aria-label={t('hierarchy.heading')}>
        <h4>{t('hierarchy.heading')}</h4>
        <p className="connection-help">{t('hierarchy.help')}</p>
        {savedLevels === null ? <div className="hierarchy-presets" role="group" aria-label={t('hierarchy.presets')}>
          {presets.map(preset => <ActionButton label={preset.label} key={preset.key} disabled={busy !== null || disabled} aria-pressed={JSON.stringify(levels) === JSON.stringify(preset.levels)} onClick={() => changeLevels(preset.levels)} />)}
        </div> : <Notice tone="success">{t('hierarchy.saved')}</Notice>}
        <ol className="hierarchy-path" aria-label={t('hierarchy.path')}>
          {[connection.name, ...levels.map(label), t('hierarchy.wells')].map((name, index) => <li key={index}>{name}</li>)}
        </ol>
        {levels.length === 0 && <p className="connection-help">{t('connections.importNoLevels')}</p>}
        {savedLevels === null && <CollapsibleSection title={t('hierarchy.customize')} className="hierarchy-custom">
          <ol className="connection-levels">
            {levels.map((key, index) => <li key={key}>
              <span>{t('connections.importLevel', { number: index + 1, field: label(key) })}</span>
              <div className="connection-actions">
                <ActionButton icon={ArrowUp} iconOnly label={t('connections.importMoveUp', { field: label(key) })} disabled={busy !== null || disabled || index === 0} onClick={() => move(index, -1)} />
                <ActionButton icon={ArrowDown} iconOnly label={t('connections.importMoveDown', { field: label(key) })} disabled={busy !== null || disabled || index === levels.length - 1} onClick={() => move(index, 1)} />
                <ActionButton icon={X} iconOnly label={t('connections.importRemove', { field: label(key) })} disabled={busy !== null || disabled} onClick={() => changeLevels(levels.filter(item => item !== key))} />
              </div>
            </li>)}
          </ol>
          {unused.length > 0 && levels.length < 5 && <div className="connection-control-row">
            <SelectField label={t('connections.importAddLevel')} value={nextLevel} disabled={busy !== null || disabled} onChange={event => setNextLevel(event.target.value)}>
              <option value="">{t('connections.importChooseLevel')}</option>
              {unused.map(field => <option key={field.key} value={field.key}>{field.label}</option>)}
            </SelectField>
            <ActionButton label={t('hierarchy.add')} disabled={busy !== null || disabled || !unused.some(field => field.key === nextLevel)} onClick={() => { changeLevels([...levels, nextLevel]); setNextLevel(''); }} />
          </div>}
        </CollapsibleSection>}
        {legacy && <div className="connection-legacy">
          <p className="connection-help">{t('hierarchy.legacy')}</p>
          <CheckboxField label={t('hierarchy.adoptChoice')} checked={adoptExistingHierarchy} disabled={busy !== null || disabled}
            onChange={event => { setAdoptExistingHierarchy(event.target.checked); setReviewed(null); setConfirming(false); }} />
        </div>}
      </section>
      {!selection && <Notice>{t('hierarchy.needsSelection', assetWords(adapter))}</Notice>}
      {selectedCount !== null && selectedCount > 5000 && <Notice tone="warning">{t('inventory.batchLimit')}</Notice>}
      <div className="hierarchy-review-action">
        <p className="connection-help">{t('hierarchy.reviewHelp')}</p>
        <ActionButton label={busy === 'review' ? t('connections.importReviewing') : t('connections.importReview')} variant="primary" disabled={busy !== null || !ready} onClick={() => void review()} />
      </div>
      {error && <Notice tone="error">{error}</Notice>}
      {preview && <ImportReview preview={preview} label={label} busy={busy} disabled={!ready} confirming={confirming}
        onConfirm={() => setConfirming(true)} onCancel={() => setConfirming(false)} onApply={() => void apply()} />}
      {result && (
        <Notice tone="success"><div className="connection-test-result">
          <strong>{result.hierarchyAdopted && result.wellsCreated === 0 ? t('hierarchy.adopted') : t('connections.importDone', { wells: result.wellsCreated, groups: result.groupsCreated })}</strong>
          {result.groupsReused > 0 && <span>{t('connections.importReused', { count: result.groupsReused })}</span>}
          {result.alreadyImported > 0 && <span>{t('connections.importSkipped', { count: result.alreadyImported })}</span>}
          <ContextLink href="#assets" label={t('connections.importOpenAssets')} />
          <ContextLink href={'#assets/' + encodeURIComponent('new-view:' + connection.id)} label={t('assetViews.create')} />
        </div></Notice>
      )}
    </section>
  );
}

function ImportReview({ preview, label, busy, disabled, confirming, onConfirm, onCancel, onApply }: {
  preview: ImportPreview; label: (key: string) => string; busy: 'review' | 'import' | null; disabled: boolean; confirming: boolean;
  onConfirm: () => void; onCancel: () => void; onApply: () => void;
}) {
  const shownGroups = firstGroups(preview.groups, renderBudget);
  return (
    <div className="connection-review" aria-label={t('connections.importReviewLabel')} role="group">
      <Notice>
        <strong>{t('connections.importSummary', { wells: preview.objectCount, groups: preview.groupCount })}</strong>
        {preview.levels.length > 0 && ' ' + t('connections.importGroupedBy', { fields: preview.levels.map(label).join(' › ') })}
      </Notice>
      {preview.adoptingHierarchy && <Notice>{t('hierarchy.adoptSummary', { wells: preview.existingWells ?? 0, groups: preview.groupsToAdopt ?? 0 })}</Notice>}
      {preview.alreadyImported > 0 && <p className="connection-help">{t('connections.importSkipped', { count: preview.alreadyImported })}</p>}
      {preview.fallbackObjectCount > 0 && <p className="connection-help">{t('connections.importFallback', { count: preview.fallbackObjectCount })}</p>}
      {preview.typesToCreate.length > 0 && <p className="connection-help">{t('connections.importTypes', { types: preview.typesToCreate.join(', ') })}</p>}
      {preview.warnings.map(warning => <Notice key={warning} tone="warning">{warning}</Notice>)}
      {preview.conflicts.map(conflict => <Notice key={conflict} tone="error">{conflict}</Notice>)}
      {preview.actingAs && <p className="connection-help">{t('connections.findActingAs', { account: preview.actingAs })}</p>}
      {preview.groups.length > 0 && <ul className="connection-tree">{shownGroups.map(group => <GroupNode key={group.key ?? group.name} group={group} />)}</ul>}
      {preview.rootObjectCount > 0 && <p className="connection-help">{t('connections.importRoot', { count: preview.rootObjectCount })}</p>}
      {preview.objectCount === 0 && !preview.adoptingHierarchy
        ? <EmptyState>{t('connections.importNothing')}</EmptyState>
        : confirming ? (
          <FormActions>
            <span>{preview.adoptingHierarchy ? t('hierarchy.adoptConfirm', { count: preview.objectCount, existing: preview.existingWells ?? 0 }) : t('connections.importConfirm', { count: preview.objectCount })}</span>
            <ActionButton label={t('connections.importNo')} disabled={busy !== null || disabled} onClick={onCancel} />
            <ActionButton label={busy === 'import' ? t('connections.importing') : t('connections.importYes')} variant="primary" disabled={busy !== null || disabled || !preview.canImport} onClick={onApply} />
          </FormActions>
        ) : (
          <ActionButton variant="primary" disabled={busy !== null || disabled || !preview.canImport} onClick={onConfirm}
            label={preview.adoptingHierarchy && preview.objectCount === 0 ? t('hierarchy.adoptButton') : t('connections.importButton', { count: preview.objectCount })} />
        )}
    </div>
  );
}

type ShownGroup = Omit<ImportGroup, 'children'> & { children: ShownGroup[] };

/** The first `limit` groups in reading order (a parent before its children), so a very large preview stays usable. */
function firstGroups(groups: readonly ImportGroup[], limit: number): ShownGroup[] {
  let left = limit;
  const take = (level: readonly ImportGroup[]): ShownGroup[] => {
    const shown: ShownGroup[] = [];
    for (const group of level) {
      if (left <= 0) break;
      left -= 1;
      shown.push({ ...group, children: take(group.children) });
    }
    return shown;
  };
  return take(groups);
}

function GroupNode({ group }: { group: ShownGroup }) {
  return (
    <li>
      <span>{group.name}{group.isFallback ? ` (${t('connections.importFallbackTag')})` : ''}</span>
      {group.sourceIdentity && <small className="connection-help"> · {t('inventory.sourceId', { id: group.sourceIdentity })}</small>}
      {' '}<small>{t('connections.importGroupCount', { count: group.objectCount })}</small>
      {group.sampleNames.length > 0 && <small className="connection-help"> — {group.sampleNames.join(', ')}</small>}
      {group.children.length > 0 && <ul>{group.children.map(child => <GroupNode key={child.key ?? child.name} group={child} />)}</ul>}
    </li>
  );
}
