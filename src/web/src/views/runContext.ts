import type {
  AssetResponse,
  ConfiguredLogicResponse,
  ExecutionResponse,
  ExecutionStatus,
} from '../api/generated/v1/types.gen';
import type { OwnerGroup } from './assetHierarchy';
import { configurationRevision } from './configuredLogicViews';
import { inputName, inputsOf, parseManifest } from './contractManifest';

export type RunContext = {
  /** The customer's name for the logic, when the configuration is in the loaded list. */
  logicName: string | null;
  revisionNumber: number | null;
  /**
   * Full identity of each asset the run ran for: name and owning connection (falls back to short ids for assets not
   * loaded). For detail views and search; a list or table names the asset with `executionAssetLabel` instead.
   */
  assetLabels: string[];
  /** The same assets by id, in the same order, so a page can link to them. */
  assetIds: string[];
};

export const shortId = (id: string) => (id.length > 12 ? `${id.slice(0, 8)}…` : id);

/**
 * The assets a run was made for, as the run itself reports them: one for a run of a single-asset role (each bound
 * asset or View member gets its own run), several only for a run that combines several roles. Never the
 * configuration's bindings, which name every asset the logic is set up for, not the one this run ran for (ADR-017).
 */
export function runAssetIds(execution: Pick<ExecutionResponse, 'assetId' | 'assetIds'>): string[] {
  if (execution.assetIds?.length) return [...execution.assetIds];
  return execution.assetId ? [execution.assetId] : [];
}

/**
 * Joins a run to the names a person recognises, using the already loaded lists. The run says which assets it ran
 * for; the configuration only names the logic and the revision. Anything not in the loaded lists stays a short id.
 */
export function describeRunContext(
  execution: Pick<ExecutionResponse, 'logicInstanceId' | 'configurationRevisionId' | 'assetId' | 'assetIds'>,
  configurations: readonly ConfiguredLogicResponse[],
  assets: readonly AssetResponse[],
  owners: readonly OwnerGroup[] = [],
): RunContext {
  const { configuration, revision } = runRevision(execution, configurations);
  const assetIds = runAssetIds(execution);
  return {
    logicName: configuration?.name ?? null,
    revisionNumber: revision?.revisionNumber ?? null,
    assetLabels: assetIds.map((id) => assetIdentityLabel(id, assets, owners)),
    assetIds,
  };
}

/** The run's configuration and the exact revision it ran, when both are in the loaded list. */
function runRevision(
  execution: Pick<ExecutionResponse, 'logicInstanceId' | 'configurationRevisionId'>,
  configurations: readonly ConfiguredLogicResponse[],
) {
  const configuration = configurations.find((item) => item.id === execution.logicInstanceId);
  const revision = configuration?.revisions?.find((item) => item.id === execution.configurationRevisionId);
  return { configuration, revision };
}

export type RunModuleNames = {
  /** The module's display name from the manifest pinned on the run's revision. */
  moduleName: string | null;
  /** Each input's name by requirement id, as authoring names it (its alias, else its quantity). */
  inputNames: ReadonlyMap<string, string>;
};

/**
 * Names that only the module's manifest knows. A run records requirement ids ("input-1") and the module id
 * ("authoring.<guid>"); the revision the run executed pins the manifest that names them, so a run reads the same
 * as its authoring. Parsed per run detail, not per list row.
 */
export function describeRunModule(
  execution: Pick<ExecutionResponse, 'logicInstanceId' | 'configurationRevisionId'>,
  configurations: readonly ConfiguredLogicResponse[],
): RunModuleNames {
  const manifestJson = runRevision(execution, configurations).revision?.moduleManifestJson ?? '';
  const displayName = parseManifest(manifestJson)?.displayName;
  const inputNames = new Map(
    inputsOf(manifestJson).flatMap((port) => {
      const name = inputName(port);
      return typeof port.id === 'string' && name ? [[port.id, name] as const] : [];
    }),
  );
  return { moduleName: typeof displayName === 'string' && displayName.trim() ? displayName.trim() : null, inputNames };
}

/** "North Well", "North Well, South Well" or "North Well +2 more". */
export function summarizeAssetLabels(labels: readonly string[], maximum = 2): string {
  if (labels.length <= maximum) return labels.join(', ');
  return `${labels.slice(0, maximum).join(', ')} +${labels.length - maximum} more`;
}

/**
 * The asset cell of a run in a list or table (Runs, Overview), for single-asset and configured multi-asset runs
 * alike. Each asset is named as `assetShortLabel` names it, so the connection appears only where the view does not
 * already show it and a name is ambiguous.
 */
export function executionAssetLabel(
  execution: Pick<ExecutionResponse, 'assetExternalId' | 'assetId' | 'assetIds'>,
  context: Pick<RunContext, 'assetIds'>,
  assets: readonly AssetResponse[],
  owners: readonly OwnerGroup[],
  scope: AssetLabelScope = {},
): string {
  if (execution.assetExternalId) return execution.assetExternalId;
  if (context.assetIds.length > 0) {
    return summarizeAssetLabels(context.assetIds.map((id) => assetShortLabel(id, assets, owners, scope)));
  }
  return execution.assetId ? shortId(execution.assetId) : '—';
}

/** Names of every asset any saved revision of the configuration is set up for. */
export function configurationAssetLabels(
  configuration: ConfiguredLogicResponse,
  assets: readonly AssetResponse[],
): string[] {
  const ids = [
    ...new Set(
      (configuration.revisions ?? []).flatMap((revision) =>
        (revision.assetBindings ?? []).flatMap((binding) => (binding.assetId ? [binding.assetId] : [])),
      ),
    ),
  ];
  const names = new Map(assets.flatMap((asset) => (asset.id ? [[asset.id, asset.name ?? ''] as const] : [])));
  return ids.map((id) => names.get(id) || shortId(id));
}

/**
 * The assets currently targeted by a configuration. Historical revisions must not be combined
 * into the Logic grid: they may refer to assets that this configuration no longer uses.
 */
export function configurationTargetAssetIds(configuration: ConfiguredLogicResponse): string[] {
  const revision = configurationRevision(configuration);
  return [...new Set((revision?.assetBindings ?? []).flatMap((binding) => (binding.assetId ? [binding.assetId] : [])))];
}

/** User-facing asset identity; a source name only comes from that asset's owning Connection. */
export function assetIdentityLabel(
  id: string | null | undefined,
  assets: readonly AssetResponse[],
  owners: readonly OwnerGroup[],
): string {
  if (!id) return '—';
  const asset = assets.find((item) => item.id === id);
  if (!asset?.name) return shortId(id);
  const connectionName = (item: AssetResponse) =>
    owners.find((owner) => owner.connectionId && owner.connectionId === item.ownerConnectionId)?.name ?? null;
  const source = connectionName(asset);
  const label = source ? `${asset.name} (${source})` : asset.name;
  // If the owning source cannot be named, two otherwise distinct assets may still
  // have identical labels. Append the short ID only when the displayed labels collide.
  const ambiguous = assets.some(
    (other) => other.id !== id && other.name === asset.name && connectionName(other) === source,
  );
  return ambiguous ? `${label} · ${shortId(id)}` : label;
}

/** What the surrounding view already says about the assets it lists. */
export type AssetLabelScope = {
  /** The connection the view already names for this row, such as a group heading. */
  shownConnectionId?: string | null;
};

/**
 * How a list or table names an asset. Each fact appears once and the connection sits beside a name only to resolve
 * ambiguity (the shared table rules in docs/design/overview-redesign-plan.md); detail views use `assetIdentityLabel`.
 *
 * - The asset's own name, when no other loaded asset could be mistaken for it.
 * - Under a heading that names the asset's connection, same-named assets of other connections are already told apart
 *   by their own headings; a same-named asset in this connection adds the short ID.
 * - Under a heading that names another connection, the asset's own connection is news, so it is named.
 * - With no connection shown, a shared name adds the connection, and the short ID if that still collides.
 */
export function assetShortLabel(
  id: string | null | undefined,
  assets: readonly AssetResponse[],
  owners: readonly OwnerGroup[],
  scope: AssetLabelScope = {},
): string {
  if (!id) return '—';
  const asset = assets.find((item) => item.id === id);
  if (!asset?.name) return shortId(id);
  const shown = scope.shownConnectionId ?? null;
  const owner = asset.ownerConnectionId ?? null;
  if (shown && owner && owner !== shown) return assetIdentityLabel(id, assets, owners);
  const namesakes = assets.filter((other) => other.id !== id && other.name === asset.name);
  if (namesakes.length === 0) return asset.name;
  if (!shown) return assetIdentityLabel(id, assets, owners);
  return namesakes.some((other) => (other.ownerConnectionId ?? null) === owner)
    ? `${asset.name} · ${shortId(id)}`
    : asset.name;
}

/**
 * A configuration's targets in a list row (Logic grid): names as `assetShortLabel` gives them, so the connection appears
 * only to tell two same-named assets apart, with an accurate remainder count.
 */
export function configuredTargetLabel(
  assetIds: readonly string[],
  assets: readonly AssetResponse[],
  owners: readonly OwnerGroup[],
  maximum = 2,
): string {
  // Preserve the full count without resolving thousands of off-screen asset names.
  if (assetIds.length === 0) return '—';
  const labels = assetIds.slice(0, maximum).map((id) => assetShortLabel(id, assets, owners));
  return assetIds.length > maximum ? `${labels.join(', ')} +${assetIds.length - maximum} more` : labels.join(', ');
}

/**
 * The newest run of each configuration, and how each of its assets' latest runs went. A configuration on several assets
 * runs once per asset (ADR-017), so one run's status says nothing about the others: `failed`, `pending` and `healthy`
 * count each asset's own latest run, and `assetCount` how many assets ran.
 */
export type LatestConfigurationRun = {
  requestedAtUtc: string;
  status: string | null;
  assetCount: number;
  failed: number;
  pending: number;
  healthy: number;
};

/** Run states every page counts as failed, and as still under way, so no two pages disagree on a run's outcome. */
export const FAILED_RUN_STATUSES: readonly string[] = ['Failed', 'TimedOut', 'Suspended'] satisfies ExecutionStatus[];
export const PENDING_RUN_STATUSES: readonly string[] = [
  'Requested',
  'Queued',
  'Starting',
  'Running',
  'Waiting',
] satisfies ExecutionStatus[];

/** Newest recorded run per configuration, and each of its assets' latest outcome, from the runs already loaded. */
export function latestRunByConfiguration(
  executions: readonly Pick<
    ExecutionResponse,
    'logicInstanceId' | 'requestedAtUtc' | 'status' | 'assetId' | 'assetIds'
  >[],
): Map<string, LatestConfigurationRun> {
  // The newest run per configuration and per asset (or per set of assets, for a run that combines several).
  const perAsset = new Map<string, Map<string, { time: number; requestedAtUtc: string; status: string | null }>>();
  for (const run of executions) {
    if (!run.logicInstanceId || !run.requestedAtUtc) continue;
    const time = Date.parse(run.requestedAtUtc);
    if (!Number.isFinite(time)) continue;
    const assets = perAsset.get(run.logicInstanceId) ?? new Map();
    perAsset.set(run.logicInstanceId, assets);
    const key = runAssetIds(run).join(',');
    const current = assets.get(key);
    if (!current || time > current.time)
      assets.set(key, { time, requestedAtUtc: run.requestedAtUtc, status: run.status ?? null });
  }
  return new Map(
    [...perAsset].map(([id, assets]) => {
      const latest = [...assets.values()];
      const newest = latest.reduce((a, b) => (b.time > a.time ? b : a));
      const failed = latest.filter((run) => FAILED_RUN_STATUSES.includes(run.status ?? '')).length;
      const pending = latest.filter((run) => PENDING_RUN_STATUSES.includes(run.status ?? '')).length;
      return [
        id,
        {
          requestedAtUtc: newest.requestedAtUtc,
          status: newest.status,
          assetCount: latest.length,
          failed,
          pending,
          healthy: latest.length - failed - pending,
        },
      ];
    }),
  );
}
