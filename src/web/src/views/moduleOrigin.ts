import { t } from '../localization';

/** What a module was made from, as the server records it (ADR-016); it is the module's history, never its identity. */
export type ModuleOrigin = { kind?: string | null; sourceId?: string | null; sourceTitle?: string | null };

/** One line saying where a module came from, or null when it was started blank, imported, or the origin is not one we know. */
export function moduleOriginText(origin: ModuleOrigin | null | undefined): string | null {
  const title = origin?.sourceTitle?.trim();
  if (!title) return null;
  return origin?.kind === 'Sample' ? t('flow.originSample', { title }) : null;
}
