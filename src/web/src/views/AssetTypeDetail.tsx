import { DataTable } from '../components/DataTable';
import { ActionButton } from '../components/ActionButton';
import type { AssetTypeResponse } from '../api/generated/v1/types.gen';
import { CloseButton } from '../components/CloseButton';
import { formatTimestamp } from '../format';
import { t } from '../localization';
import { Status } from '../components/Status';
import { AssetTypeActions } from './AssetTypeActions';
import { CodeBlock } from '../components/CodeBlock';
import { CollapsibleSection, DetailSection } from '../components/Section';

interface SchemaField { name: string; type: string; rules: string; required: boolean }

/** Reads the supported JSON Schema subset into rows; anything unreadable yields no rows. */
export function schemaFields(json: string | null | undefined): SchemaField[] {
  try {
    const schema: unknown = JSON.parse(json ?? '{}');
    const root = schema as { properties?: Record<string, Record<string, unknown>>; required?: unknown };
    if (!root || typeof root.properties !== 'object' || root.properties === null) return [];
    const required = Array.isArray(root.required) ? root.required : [];
    return Object.entries(root.properties).map(([name, def]) => {
      const rules: string[] = [];
      if (Array.isArray(def?.enum)) rules.push(`one of ${def.enum.join(', ')}`);
      if (def?.minimum !== undefined) rules.push(`min ${String(def.minimum)}`);
      if (def?.maximum !== undefined) rules.push(`max ${String(def.maximum)}`);
      if (def?.minLength !== undefined) rules.push(`min length ${String(def.minLength)}`);
      if (def?.maxLength !== undefined) rules.push(`max length ${String(def.maxLength)}`);
      const title = typeof def?.title === 'string' ? def.title : '';
      return {
        name: title ? `${title} (${name})` : name,
        type: typeof def?.type === 'string' ? def.type : '',
        rules: rules.join('; '),
        required: required.includes(name),
      };
    });
  } catch {
    return [];
  }
}

export function AssetTypeDetail({ type, count, countKnown = true, canHide = false, canManage = false, onChanged, onShowAssets, onClose }: {
  type: AssetTypeResponse;
  count: number;
  countKnown?: boolean;
  canHide?: boolean;
  canManage?: boolean;
  onChanged?: () => Promise<void>;
  onShowAssets: (typeName: string) => void;
  onClose: () => void;
}) {
  const fields = schemaFields(type.attributeSchemaJson);
  const name = type.displayName ?? type.key ?? '';
  return (
    <div className="asset-type-page">
      <header className="asset-type-header">
        <div>
          <h3>{name}</h3>
          <p className="asset-type-meta">
            {type.key} · v{type.schemaVersion} · <Status value={type.isActive ? 'Active' : 'Hidden'} label={type.isActive ? undefined : t('assetTypes.hidden')} />
          </p>
          {!type.isActive && type.hiddenAtUtc && <p className="asset-type-meta">
            {t('assetTypes.hiddenBy', { by: type.hiddenBy ?? '', when: formatTimestamp(type.hiddenAtUtc) })}
            {type.hiddenNote ? ` · ${t('assetTypes.hiddenNote', { note: type.hiddenNote })}` : ''}</p>}
        </div>
        <CloseButton label={t('assetTypes.closeDetails')} onClick={onClose} />
      </header>
      {count > 0 && <DetailSection title={t('assetTypes.assetsTitle')}>
        <ActionButton onClick={() => onShowAssets(name)} label={t('assets.showOfType', { count, name })} />
      </DetailSection>}
      <DetailSection title={t('assetTypes.fields')}>
        {fields.length === 0 ? <p className="asset-type-meta">{t('assetTypes.noFields')}</p> : (
          <DataTable label={t('assetTypes.fields')}>
            <thead><tr>
              <th scope="col">{t('assetTypes.fieldName')}</th><th scope="col">{t('assetTypes.fieldType')}</th>
              <th scope="col">{t('assetTypes.fieldRule')}</th><th scope="col">{t('assetTypes.required')}</th>
            </tr></thead>
            <tbody>
              {fields.map(field => (
                <tr key={field.name}>
                  <td>{field.name}</td><td>{field.type}</td><td>{field.rules}</td>
                  <td>{field.required ? '✓' : ''}</td>
                </tr>
              ))}
            </tbody>
          </DataTable>
        )}
      </DetailSection>
      {onChanged && <AssetTypeActions type={type} count={count} countKnown={countKnown}
        canHide={canHide} canManage={canManage} onChanged={onChanged} />}
      <CollapsibleSection title={t('assetTypes.rawSchema')} quiet>
        <CodeBlock label={t('assetTypes.rawSchema')}>{type.attributeSchemaJson}</CodeBlock>
      </CollapsibleSection>
    </div>
  );
}
