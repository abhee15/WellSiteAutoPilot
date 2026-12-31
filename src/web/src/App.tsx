import { PageHeaderSlot } from './components/PageRefresh';
import { ModuleNames } from './components/moduleNames';
import { loadProviderNames, ProviderNames, sameProviderNames } from './components/providerNames';
import type { ProviderNameMap } from './components/providerNames';
import { canOpenSection, hasPermission, isAwaitingAccess, isSignInRequired, loadSession, sessionAccessKey } from './security/sessionAccess';
import { AwaitingAccessNotice } from './components/AwaitingAccessNotice';
import { LoadingIndicator } from './components/LoadingIndicator';
import { ErrorBoundary } from './components/ErrorBoundary';
import { Notice } from './components/Notice';
import { loadWorkspaceSnapshot, SNAPSHOT_KEYS_BY_AREA } from './views/workspaceSnapshot';
import type { SnapshotKey } from './views/workspaceSnapshot';
import { Suspense, useCallback, useEffect, useRef, useState, useMemo } from 'react';
import type {
  AssetResponse,
  AssetCreationCapabilitiesResponse,
  AssetTypeResponse,
  ConfiguredLogicResponse,
  CurrentUserResponse,
  ExecutionResponse,
  LogicModuleResponse,
  SystemHealthResponse,
} from './api/generated/v1/types.gen';
import { t } from './localization';
import { UserMenu } from './components/UserMenu';
import { lazySection } from './components/lazySection';
import { NavigationLink } from './components/NavigationLink';
import { useNavCollapsed } from './components/useNavCollapsed';
import { useNavigationDrawer } from './components/useNavigationDrawer';
import { NavigationBar } from './components/NavigationBar';
import { CloseButton } from './components/CloseButton';
import { useSplitPaneViewport } from './components/useSplitPaneViewport';
import type { Section } from './components/NavigationLink';
import { PageHeader } from './components/PageHeader';
import { NavigationGroup } from './components/NavigationGroup';
import { firstOpenableSection, hasExplicitSection, sectionFromHash } from './routing';
import { useChangeRefresh, useLiveUpdates, usePollingRefresh } from './live/LiveUpdates';
import { keepIfSame } from './keepIfSame';

// Compatibility with existing consumers; new components live in their own files.
export { UserMenu, NavigationLink };
import { UnsavedChangesPrompt } from './components/UnsavedChangesPrompt';
import { OverviewPage } from './views/OverviewPage';

// Each section's code is fetched when it is first opened, so the first screen does not wait for all of them.
// The Overview, where most people land, is part of the first load.
const OperationsPage = lazySection(() => import('./views/OperationsPage').then(module => module.OperationsPage));
const RecommendationsPage = lazySection(() => import('./views/RecommendationsPage').then(module => module.RecommendationsPage));
const ConnectionsPage = lazySection(() => import('./views/ConnectionsPage').then(module => module.ConnectionsPage));
const StatusPage = lazySection(() => import('./views/StatusPage').then(module => module.StatusPage));
const AdministrationWorkspace = lazySection(() => import('./views/AdministrationWorkspace').then(module => module.AdministrationWorkspace));
const AssetsPage = lazySection(() => import('./views/AssetsPage').then(module => module.AssetsPage));
const LogicPage = lazySection(() => import('./views/LogicPage').then(module => module.LogicPage));
const ModuleAuthoringWorkspace = lazySection(() => import('./views/GuidedAuthoringPage').then(module => module.ModuleAuthoringWorkspace));

export function App() {
  const [section, setSection] = useState<Section>(() => sectionFromHash());
  const [systemHealth, setSystemHealth] = useState<SystemHealthResponse | null>(null);
  const [currentUser, setCurrentUser] = useState<CurrentUserResponse | null>(null);
  const mainRef = useRef<HTMLElement | null>(null);
  useSplitPaneViewport(mainRef);
  const nav = useNavCollapsed();
  const focusPage = useCallback(() => mainRef.current?.focus(), []);
  const { open: drawerOpen, buttonRef: menuButtonRef, panelRef: drawerRef, show: showDrawer, close: closeDrawer,
    followLink } = useNavigationDrawer(nav.narrow, focusPage);
  const shellClass = nav.narrow ? 'app-shell nav-phone' : nav.collapsed ? 'app-shell nav-collapsed' : 'app-shell';
  const showSnapshotRefresh = !['recommendations', 'access', 'connections', 'status'].includes(section) &&
    (section !== 'authoring' || !currentUser);
  const activeRefresh = useRef<AbortController | null>(null);
  const accessKey = useRef<string | null>(null);
  // A 401 means the browser sent no Windows credentials; polling would only repeat prompts.
  const signInRequired = useRef(false);
  const [executions, setExecutions] = useState<ExecutionResponse[]>([]);
  const [assetTypes, setAssetTypes] = useState<AssetTypeResponse[]>([]);
  const [assets, setAssets] = useState<AssetResponse[]>([]);
  const [assetCapabilities, setAssetCapabilities] = useState<AssetCreationCapabilitiesResponse | null>(null);
  const [logicModules, setLogicModules] = useState<LogicModuleResponse[]>([]);
  const [configuredLogic, setConfiguredLogic] = useState<ConfiguredLogicResponse[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [isRefreshing, setIsRefreshing] = useState(false);
  const [lastUpdated, setLastUpdated] = useState<Date | null>(null);
  // False until the first complete read for this session, so "nothing here" is never shown while loading.
  const [isLoaded, setIsLoaded] = useState(false);
  // The installed adapters' own names, for every screen that holds only an adapter key. Pending until the first read.
  const [providerNames, setProviderNames] = useState<{ names: ProviderNameMap; settled: boolean }>(
    () => ({ names: new Map(), settled: false }));

  useEffect(() => {
    const onHashChange = () => setSection(sectionFromHash());
    window.addEventListener('hashchange', onHashChange);
    return () => window.removeEventListener('hashchange', onHashChange);
  }, []);

  useEffect(() => {
    document.title = `${t(('nav.' + section) as 'nav.operations')} · WellSite AutoPilot`;
  }, [section]);

  // The default landing page moves to the first section this user may open; an explicit
  // address is respected and answered with the "not allowed" message instead.
  useEffect(() => {
    if (!currentUser || isAwaitingAccess(currentUser) || hasExplicitSection()) return;
    const landing = firstOpenableSection(currentUser);
    if (landing && landing !== 'overview') window.location.replace('#' + landing);
  }, [currentUser]);

  // The datasets the running refresh will read; null means all of them. Only meaningful while one is running.
  const inFlight = useRef<ReadonlySet<SnapshotKey> | null>(null);
  const loadedOnce = useRef(false);

  // `only` limits a refresh to the datasets a change signal names. The first load, a poll and a changed session
  // always read everything.
  const refresh = useCallback(async (only?: readonly SnapshotKey[]) => {
    let wanted: Set<SnapshotKey> | null = only && loadedOnce.current ? new Set(only) : null;
    // Only the latest refresh may update the view, so the one this call aborts must not lose its datasets.
    if (activeRefresh.current !== null && wanted !== null) {
      if (inFlight.current === null) wanted = null;
      else for (const key of inFlight.current) wanted.add(key);
    }
    inFlight.current = wanted;
    activeRefresh.current?.abort();
    const controller = new AbortController();
    activeRefresh.current = controller;
    setIsRefreshing(true);

    const clearWorkspace = () => {
      setSystemHealth(null); setExecutions([]); setAssetTypes([]); setAssets([]);
      setAssetCapabilities(null); setLogicModules([]); setConfiguredLogic([]); setLastUpdated(null);
      setIsLoaded(false); loadedOnce.current = false;
    };
    try {
      const user = await loadSession(controller.signal);
      if (controller.signal.aborted) return;
      signInRequired.current = false;
      const nextKey = sessionAccessKey(user);
      if (nextKey !== accessKey.current) { clearWorkspace(); wanted = null; }
      accessKey.current = nextKey;
      setCurrentUser(user);
      // Provider names change only when an adapter is installed, so only a full refresh reads them. A read that fails keeps
      // the names already shown and is not a partial refresh: a screen still has the key to fall back on.
      const namesRead = wanted === null ? loadProviderNames(controller.signal).catch(() => null) : null;
      const snapshot = await loadWorkspaceSnapshot(user, controller.signal, fetch, wanted);
      const names = await namesRead;
      if (controller.signal.aborted) return;
      if (namesRead !== null) setProviderNames(current => {
        const next = names === null || sameProviderNames(current.names, names) ? current.names : names;
        return current.settled && next === current.names ? current : { names: next, settled: true };
      });
      const effectiveUser = { ...user, permissions: user.permissions.filter(p => !snapshot.deniedPermissions.includes(p)) };
      accessKey.current = sessionAccessKey(effectiveUser);
      setCurrentUser(effectiveUser);
      // A dataset that could not be read this time keeps its last good copy instead of emptying the page.
      const fresh = (key: SnapshotKey) => (wanted === null || wanted.has(key)) && !snapshot.unavailable.includes(key);
      if (fresh('system')) setSystemHealth(snapshot.system);
      if (fresh('executions')) setExecutions(snapshot.executions);
      // Unchanged lists keep their identity, so a refresh that found nothing new redraws nothing below.
      if (fresh('assetTypes')) setAssetTypes(current => keepIfSame(current, snapshot.assetTypes));
      if (fresh('assets')) setAssets(current => keepIfSame(current, snapshot.assets));
      if (fresh('capabilities')) setAssetCapabilities(snapshot.capabilities);
      if (fresh('modules')) setLogicModules(current => keepIfSame(current, snapshot.modules));
      if (fresh('configurations')) setConfiguredLogic(current => keepIfSame(current, snapshot.configurations));
      setIsLoaded(true); loadedOnce.current = true;
      setError(snapshot.deniedPermissions.length ? t('refresh.accessChanged')
        : snapshot.incomplete ? t('refresh.partial') : null);
      setLastUpdated(new Date());
    } catch (reason) {
      if (controller.signal.aborted ||
          (reason instanceof DOMException && reason.name === 'AbortError')) return;

      clearWorkspace(); setCurrentUser(null); accessKey.current = null;
      signInRequired.current = isSignInRequired(reason);
      setError(t(signInRequired.current ? 'refresh.signInRequired' : 'refresh.sessionUnavailable'));
    } finally {
      if (activeRefresh.current === controller) {
        activeRefresh.current = null; inFlight.current = null;
        setIsRefreshing(false);
      }
    }
  }, []);

  useEffect(() => {
    void refresh();
    return () => {
      activeRefresh.current?.abort();
      activeRefresh.current = null;
    };
  }, [refresh]);

  // Polling stays the fallback: every 10 s without a live connection, about once a minute with one.
  // A poll never interrupts a load that is still running: the first request to a Negotiate site can outlast the
  // interval (sign-in prompt, Kerberos/NTLM round trips), and aborting it restarts the handshake and re-prompts.
  usePollingRefresh(() => { if (!signInRequired.current && activeRefresh.current === null) void refresh(); });
  // The workspace snapshot covers these four areas; the Server names the one that changed, and only its datasets
  // are read again. (The hook reports no area, so each area subscribes for itself.)
  useChangeRefresh(['executions'], () => { if (!signInRequired.current) void refresh(SNAPSHOT_KEYS_BY_AREA.executions); });
  useChangeRefresh(['assets'], () => { if (!signInRequired.current) void refresh(SNAPSHOT_KEYS_BY_AREA.assets); });
  useChangeRefresh(['configured-logic'], () => { if (!signInRequired.current) void refresh(SNAPSHOT_KEYS_BY_AREA['configured-logic']); });
  useChangeRefresh(['modules'], () => { if (!signInRequired.current) void refresh(SNAPSHOT_KEYS_BY_AREA.modules); });
  // Connect only with a verified session. A session that cannot be read disconnects, so a missing
  // Windows sign-in is never retried through the hub.
  const { setEnabled: setLiveEnabled } = useLiveUpdates();
  // Later versions win, so a renamed module shows its newest name.
  const moduleNames = useMemo(() => new Map(logicModules.flatMap(module =>
    module.moduleId && module.displayName ? [[module.moduleId, module.displayName] as const] : [])), [logicModules]);
  const [headerSlot, setHeaderSlot] = useState<HTMLElement | null>(null);
  const hasSession = currentUser !== null;
  useEffect(() => {
    setLiveEnabled(hasSession);
  }, [hasSession, setLiveEnabled]);

  return (
    <ModuleNames.Provider value={moduleNames}>
    <ProviderNames.Provider value={providerNames}>
    <div className={shellClass}>
      <a className="skip-link" href="#main-content" inert={drawerOpen} onClick={event => {
        // The address is the app's router, so move focus instead of changing it.
        event.preventDefault();
        mainRef.current?.focus();
      }}>{t('page.skipToContent')}</a>
      {nav.narrow && (
        <NavigationBar buttonRef={menuButtonRef} open={drawerOpen} controls="app-navigation" onShow={showDrawer} />
      )}
      {/* A pointer shortcut only: the keyboard closes the drawer with Escape or its close button. */}
      {drawerOpen && <div className="nav-scrim" aria-hidden="true" onClick={closeDrawer} />}
      {/* Delegated: the links inside are keyboard operable, and activating one raises this click. */}
      {/* eslint-disable-next-line jsx-a11y/click-events-have-key-events, jsx-a11y/no-noninteractive-element-interactions */}
      <aside className="navigation" id="app-navigation" ref={drawerRef} hidden={nav.narrow && !drawerOpen}
        onClick={event => followLink(event.target)}>
        <div className="product-mark">
          <div className="product-name">
            <span className="product-kicker">Weatherford</span>
            <strong>WellSite AutoPilot</strong>
          </div>
          {nav.narrow ? (
            <CloseButton className="nav-drawer-close" label={t('nav.closeMenu')} onClick={closeDrawer} />
          ) : (
            <button type="button" className="nav-toggle" aria-expanded={!nav.collapsed} aria-controls="primary-nav"
              aria-label={t(nav.collapsed ? 'nav.expand' : 'nav.collapse')} title={t(nav.collapsed ? 'nav.expand' : 'nav.collapse')}
              onClick={nav.toggle}>
              <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" strokeWidth="1.75"
                strokeLinecap="round" strokeLinejoin="round" aria-hidden="true" focusable="false">
                <path d="M4 5h16v14H4zM9 5v14" />
                <path d={nav.collapsed ? 'M13 9l3 3-3 3' : 'M16 9l-3 3 3 3'} />
              </svg>
            </button>
          )}
        </div>
        <nav aria-label={t('page.primaryNavigation')} id="primary-nav">
          <NavigationGroup id="nav-group-operate" label={t('nav.groupOperate')}>
            {[canOpenSection(currentUser, 'overview') && <NavigationLink key="overview" section="overview" current={section}>{t('nav.overview')}</NavigationLink>,
              canOpenSection(currentUser, 'operations') && <NavigationLink key="operations" section="operations" current={section}>{t('nav.operations')}</NavigationLink>,
              canOpenSection(currentUser, 'recommendations') && <NavigationLink key="recommendations" section="recommendations" current={section}>{t('nav.recommendations')}</NavigationLink>]}
          </NavigationGroup>
          <NavigationGroup id="nav-group-configure" label={t('nav.groupConfigure')}>
            {[canOpenSection(currentUser, 'assets') && <NavigationLink key="assets" section="assets" current={section}>{t('nav.assets')}</NavigationLink>,
              canOpenSection(currentUser, 'logic') && <NavigationLink key="logic" section="logic" current={section}>{t('nav.logic')}</NavigationLink>,
              canOpenSection(currentUser, 'authoring') && <NavigationLink key="authoring" section="authoring" current={section}>{t('nav.authoring')}</NavigationLink>]}
          </NavigationGroup>
          <NavigationGroup id="nav-group-administer" label={t('nav.groupAdminister')}>
            {[canOpenSection(currentUser, 'connections') && <NavigationLink key="connections" section="connections" current={section}>{t('nav.connections')}</NavigationLink>,
              canOpenSection(currentUser, 'status') && <NavigationLink key="status" section="status" current={section}>{t('nav.status')}</NavigationLink>,
              canOpenSection(currentUser, 'access') && <NavigationLink key="access" section="access" current={section}>{t('nav.access')}</NavigationLink>]}
          </NavigationGroup>
        </nav>
        <UserMenu user={currentUser} isLoading={isRefreshing} />
      </aside>

      <main className="content" id="main-content" tabIndex={-1} ref={mainRef} inert={drawerOpen}>
        <PageHeader
          section={section}
          isRefreshing={showSnapshotRefresh && isRefreshing}
          lastUpdated={showSnapshotRefresh ? lastUpdated : null}
          onRefresh={showSnapshotRefresh ? () => void refresh() : undefined}
          slotRef={setHeaderSlot}
        />

        <PageHeaderSlot.Provider value={headerSlot}>
        <ErrorBoundary scope="page" key={section}>
        <div className="page-body">
          <UnsavedChangesPrompt />
          {error && (
            <Notice tone="error">{error}</Notice>
          )}

          {/* Until the session is read there is nothing else to show, so say so instead of leaving the page blank. */}
          {!currentUser && !error && <LoadingIndicator size="large" label={t('session.opening')} />}
          {isAwaitingAccess(currentUser) && currentUser && <AwaitingAccessNotice user={currentUser} />}
          {currentUser && !isAwaitingAccess(currentUser) && section !== 'access' && !canOpenSection(currentUser, section) && (
            <Notice tone="error">{t('session.sectionDenied')}</Notice>
          )}
          <Suspense fallback={<LoadingIndicator size="large" label={t('page.openingSection')} />}>
          {section === 'overview' && canOpenSection(currentUser, section) && (
            <OverviewPage
              key={JSON.stringify([currentUser?.userId, currentUser?.permissions])}
              permissions={currentUser?.permissions ?? []}
              userId={currentUser?.userId}
              systemHealth={systemHealth}
              executions={executions}
              assets={assets}
              configuredLogic={configuredLogic}
              modules={logicModules}
              isLoaded={isLoaded}
            />
          )}
          {section === 'operations' && canOpenSection(currentUser, section) && (
            <OperationsPage
              key={JSON.stringify([currentUser?.userId, currentUser?.permissions])}
              executions={executions}
              assets={assets}
              configuredLogic={configuredLogic}
              isLoaded={isLoaded}
              userId={currentUser?.userId}
              canReadConnections={hasPermission(currentUser, 'connections.read')}
              canReadRecommendations={hasPermission(currentUser, 'recommendations.read')}
              canReadAssets={hasPermission(currentUser, 'assets.read')}
            />
          )}
          {section === 'recommendations' && canOpenSection(currentUser, section) && (
            <RecommendationsPage
              key={JSON.stringify([currentUser?.userId, currentUser?.permissions])}
              userId={currentUser?.userId}
              permissions={currentUser?.permissions}
              assets={assets}
              configuredLogic={configuredLogic}
            />
          )}
          {section === 'connections' && canOpenSection(currentUser, section) && (
            <ConnectionsPage key={JSON.stringify([currentUser?.userId, currentUser?.permissions])}
              canManage={hasPermission(currentUser, 'connections.manage')} />
          )}
          {section === 'status' && canOpenSection(currentUser, section) && (
            <StatusPage key={JSON.stringify([currentUser?.userId, currentUser?.permissions])}
              canSeeServices={hasPermission(currentUser, 'connections.read') || hasPermission(currentUser, 'security.manage')}
              canSeeConnections={hasPermission(currentUser, 'connections.read')} />
          )}
          {section === 'access' && (
            currentUser?.userId && canOpenSection(currentUser, 'access')
              ? <AdministrationWorkspace key={currentUser.userId} currentUserId={currentUser.userId}
                assets={assets} canReadAssets={hasPermission(currentUser, 'assets.read')} />
              : <Notice tone="error">{t('access.denied')}</Notice>
          )}
          {section === 'assets' && canOpenSection(currentUser, section) && (
            <AssetsPage
              key={JSON.stringify([currentUser?.userId, currentUser?.permissions])}
              assetTypes={assetTypes}
              assets={assets}
              isLoaded={isLoaded}
              userId={currentUser?.userId}
              capabilities={assetCapabilities}
              permissions={currentUser?.permissions ?? []}
              onRefresh={refresh}
            />
          )}
          {section === 'authoring' && canOpenSection(currentUser, section) && (
            <ModuleAuthoringWorkspace
              key={JSON.stringify([currentUser?.userId, currentUser?.permissions])}
              permissions={currentUser?.permissions ?? []}
              onRefresh={refresh}
            />
          )}
          {section === 'logic' && canOpenSection(currentUser, section) && (
            <LogicPage
              key={JSON.stringify([currentUser?.userId, currentUser?.permissions])}
              userId={currentUser?.userId}
              assets={assets}
              assetTypes={assetTypes.filter(type => type.isActive !== false)}
              onRefresh={refresh}
              modules={logicModules}
              configuredLogic={configuredLogic}
              executions={executions}
              isLoaded={isLoaded}
              permissions={currentUser?.permissions ?? []}
            />
          )}
          </Suspense>
        </div>
        </ErrorBoundary>
        </PageHeaderSlot.Provider>
      </main>
    </div>
    </ProviderNames.Provider>
    </ModuleNames.Provider>
  );
}
