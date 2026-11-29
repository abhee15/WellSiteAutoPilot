import { createRoot } from 'react-dom/client';
import { SchedulesOverview } from '../../src/views/SchedulesOverview';
import '@fontsource/roboto/latin-400.css';
import '@fontsource/roboto/latin-500.css';
import '../../src/tokens.css';
import '../../src/styles.css';
import '../../src/views/splitLayout.css';

// Synthetic data. Long names are deliberate: they are what squeezes the other columns.
const id = (n: number) => `99999999-9999-4999-8999-${String(n).padStart(12, '0')}`;
const next = new Date(Date.now() + 3600_000).toISOString();
const configuredLogic = ['ESP frequency optimizer for Permian Pad 7', 'Gas lift injection review'].map((name, n) => ({
  id: id(n),
  name,
  activeRevisionId: id(20 + n),
  revisions: [
    {
      id: id(20 + n),
      revisionNumber: 2,
      mode: 'Shadow',
      assetBindings: [{ assetId: id(10) }, { assetId: id(11) }],
      schedule: { enabled: true, cadenceSeconds: 3600, timeZoneId: 'America/Chicago' },
    },
  ],
  nextRunAtUtc: next,
}));
createRoot(document.getElementById('root')!).render(
  <div className="app-shell nav-collapsed">
    <aside className="navigation" aria-label="Primary navigation">
      <div className="product-mark">
        <strong>WS</strong>
      </div>
    </aside>
    <main className="content">
      <header className="page-header">
        <h1>Logic setup</h1>
      </header>
      <div className="page-body">
        <div className="split-layout logic-layout">
          <SchedulesOverview
            configuredLogic={configuredLogic}
            assets={[
              { id: id(10), name: 'Well 7-12H Permian North', isActive: true },
              { id: id(11), name: 'Well 7-14H', isActive: true },
            ]}
            executions={configuredLogic.map((logic) => ({
              logicInstanceId: logic.id,
              requestedAtUtc: next,
              status: 'Completed',
            }))}
            isLoaded
          />
        </div>
      </div>
    </main>
  </div>,
);
