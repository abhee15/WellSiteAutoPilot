import type { Section } from './NavigationLink';
import { t } from '../localization';
import { LiveStatus } from './LiveStatus';
import { PageRefresh } from './PageRefresh';

export function PageHeader({
  section,
  isRefreshing,
  lastUpdated,
  onRefresh,
  slotRef,
}: {
  section: Section;
  isRefreshing: boolean;
  lastUpdated: Date | null;
  onRefresh?: () => void;
  /** Receives the element a page's own PageRefresh renders into. */
  slotRef?: (element: HTMLElement | null) => void;
}) {
  const copy = {
    overview: {
      title: t('overview.pageTitle'),
    },
    operations: {
      title: t('page.operationsTitle'),
    },
    recommendations: {
      title: t('inbox.pageTitle'),
    },
    assets: {
      title: t('page.assetsTitle'),
    },
    logic: {
      title: t('page.logicTitle'),
    },
    authoring: {
      title: t('nav.authoring'),
    },
    connections: {
      title: t('connections.pageTitle'),
    },
    status: {
      title: t('status.pageTitle'),
    },
    access: {
      title: t('access.pageTitle'),
    },
  }[section];

  return (
    <header className="page-header">
      <h1>{copy.title}</h1>
      <div className="header-actions">
        <LiveStatus />
        <PageRefresh updatedAt={lastUpdated} onRefresh={onRefresh} busy={isRefreshing}
          label={isRefreshing ? t('page.refreshing') : t('page.refresh')} />
        <div className="page-header-slot" ref={slotRef} />
      </div>
    </header>
  );
}
