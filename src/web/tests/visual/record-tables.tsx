import { useRef } from 'react';
import type { ComponentProps } from 'react';
import { createRoot } from 'react-dom/client';
import { AccessManagementPage } from '../../src/views/AccessManagementPage';
import { AssetsPage } from '../../src/views/AssetsPage';
import { LogicPage } from '../../src/views/LogicPage';
import { OperationsPage } from '../../src/views/OperationsPage';
import { RoleCatalogPage } from '../../src/views/RoleCatalogPage';
import { useSplitPaneViewport } from '../../src/components/useSplitPaneViewport';
import '@fontsource/roboto/latin-400.css';
import '@fontsource/roboto/latin-500.css';
import '../../src/tokens.css';
import '../../src/styles.css';

// Synthetic data. Long names are deliberate: they are what pushes columns and row actions off a narrow screen.
const id = (n: number) => `77777777-7777-4777-8777-${String(n).padStart(12, '0')}`;
const now = new Date().toISOString();
const response = (value: unknown) => new Response(JSON.stringify(value), { status: 200 });
const users = [1, 2].map((n) => ({
  userId: id(n),
  identityName: `PERMIAN\\production.engineer${n}`,
  displayName: 'Alexandria Hernandez-Whitfield',
  isActive: true,
  activeDirectGrantCount: n - 1,
  lastSeenAtUtc: now,
}));
const roles = [true, false].map((isSystem, n) => ({
  roleId: id(10 + n),
  key: `role-${n}`,
  name: isSystem ? 'Operator' : 'Artificial lift reviewer',
  description: 'Reviews recommendations and confirms commands for assigned pads.',
  isSystem,
  isActive: true,
  revision: 1,
  createdAtUtc: now,
  updatedAtUtc: now,
  permissions: ['assets.read'],
}));
window.fetch = async (resource) => {
  const url = new URL(String(resource), window.location.origin);
  if (url.pathname === '/api/v1/security/users/page') return response({ items: users, nextCursor: null });
  if (url.pathname === '/api/v1/security/roles') return response(roles);
  if (url.pathname === '/api/v1/security/role-permissions')
    return response([{ key: 'assets.read', category: 'Assets', scopeKind: 'ResourceScoped', isPrivileged: false }]);
  // Runs reads each asset's owning connection to group runs under it.
  if (url.pathname === '/api/v1/assets/owners')
    return response([{ connectionId: id(50), connectionName: runsConnection, assetCount: 3 }]);
  if (url.pathname === `/api/v1/executions/${id(41)}`)
    return response({
      executionId: id(41),
      assetId: id(40),
      moduleId: 'permian.esp-frequency-optimizer',
      moduleVersion: '2.4.1',
      mode: 'Recommendation',
      status: 'Completed',
      requestedAtUtc: now,
    });
  return response([]);
};
const permissions = ['assets.read', 'logic.read', 'executions.read', 'asset-types.manage'];
// A long connection name, as Windows-authenticated sources are named, heads the group of runs that read from it.
const runsConnection = 'ForeSite - PERMIANWKS06 (Kerberos, https)';
const runAssets = [
  { id: id(40), name: 'Well 7-12H Permian North', isActive: true, ownerConnectionId: id(50) },
  { id: id(43), name: 'RPOC-00007', isActive: true, ownerConnectionId: id(50) },
  { id: id(44), name: 'RPOC-00009', isActive: true, ownerConnectionId: id(50) },
];
// A configured run over two wells records no single asset; its revision names them.
const speedWatch = {
  id: id(45),
  name: 'RT Speed watch',
  revisions: [{ id: id(46), revisionNumber: 1, assetBindings: [{ assetId: id(43) }, { assetId: id(44) }] }],
};
const name = new URLSearchParams(window.location.search).get('page') ?? 'runs';
if (name === 'asset-types') window.location.hash = 'assets/types';
// `open=1` shows a record's detail pane, where heading levels and region names can go wrong.
const open = new URLSearchParams(window.location.search).has('open');
if (name === 'modules') window.location.hash = open ? `logic/modules:${id(30)}` : 'logic/modules';
if (name === 'runs' && open) window.location.hash = `operations/${id(41)}`;

function Page() {
  if (name === 'access') return <AccessManagementPage currentUserId={id(99)} onAssignRole={() => {}} />;
  if (name === 'roles') return <RoleCatalogPage />;
  if (name === 'asset-types')
    return (
      <AssetsPage
        assetTypes={[
          {
            id: id(20),
            key: 'electrical-submersible-pump',
            displayName: 'Electrical submersible pump',
            schemaVersion: 3,
            isActive: true,
          },
        ]}
        assets={[]}
        userId={id(99)}
        capabilities={null}
        onRefresh={async () => {}}
        permissions={permissions}
      />
    );
  if (name === 'modules')
    return (
      <LogicPage
        modules={
          [
            {
              id: id(30),
              moduleId: 'permian.esp-frequency-optimizer',
              displayName: 'ESP frequency optimizer',
              version: '2.4.1',
              publisher: 'Permian production engineering',
              runtime: 'DotNet',
              executionProfile: 'Isolated',
              isEnabled: true,
            },
          ] as ComponentProps<typeof LogicPage>['modules']
        }
        configuredLogic={[]}
        userId={id(99)}
        assets={[]}
        assetTypes={[]}
        onRefresh={async () => {}}
        permissions={permissions}
      />
    );
  return (
    <OperationsPage
      userId={id(99)}
      assets={runAssets}
      configuredLogic={[speedWatch] as ComponentProps<typeof OperationsPage>['configuredLogic']}
      executions={
        [
          ...[41, 42].map((n) => ({
            executionId: id(n),
            assetId: id(40),
            moduleId: 'permian.esp-frequency-optimizer',
            moduleVersion: '2.4.1',
            mode: 'Recommendation',
            status: 'Completed',
            requestedAtUtc: now,
          })),
          {
            executionId: id(47),
            assetId: null,
            logicInstanceId: speedWatch.id,
            configurationRevisionId: id(46),
            moduleId: 'rt.speed-watch',
            moduleVersion: '1.0.0',
            mode: 'Shadow',
            status: 'Completed',
            requestedAtUtc: now,
          },
        ] as ComponentProps<typeof OperationsPage>['executions']
      }
      isLoaded
    />
  );
}
function App() {
  const main = useRef<HTMLElement>(null);
  useSplitPaneViewport(main);
  return (
    <div className="app-shell nav-collapsed">
      <aside className="navigation" aria-label="Primary navigation">
        <div className="product-mark">
          <strong>WS</strong>
        </div>
      </aside>
      <main className="content" ref={main}>
        <header className="page-header">
          <h1>Records</h1>
        </header>
        <div className="page-body">
          <Page />
        </div>
      </main>
    </div>
  );
}
createRoot(document.getElementById('root')!).render(<App />);
