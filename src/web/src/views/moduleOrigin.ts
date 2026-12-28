import { t } from '../localization';

/** What a module was made from, as the server records it (ADR-016); it is the module's history, never its identity. */
export type ModuleOrigin = {
  kind?: string | null;
  sourceId?: string | null;
  sourceTitle?: string | null;
  sourceVersion?: string | null;
};

/** One line saying where a module came from; null when it was started blank or imported, or the origin is unknown. */
export function moduleOriginText(origin: ModuleOrigin | null | undefined): string | null {
  const title = origin?.sourceTitle?.trim();
  if (!title) return null;
  if (origin?.kind === 'Sample') return t('flow.originSample', { title });
  // A copy names the module and the version it was copied from (gap 11).
  if (origin?.kind === 'Module') {
    const version = origin.sourceVersion?.trim() ?? '';
    return t('flow.originModule', { title, version }).trim();
  }
  return null;
}
