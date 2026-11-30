import { createRoot } from 'react-dom/client';
import { ModulePanel } from '../../src/views/ModulePanel';
import '@fontsource/roboto/latin-400.css';
import '@fontsource/roboto/latin-500.css';
import '../../src/tokens.css';
import '../../src/styles.css';
import '../../src/views/splitLayout.css';

// Synthetic data. The full-length package hash is deliberate: it is the text that has no break point.
const module = {
  id: '99999999-9999-4999-8999-000000000001',
  moduleId: 'sample.module',
  displayName: 'ESP frequency optimizer',
  publisher: 'Sample publisher',
  version: '1.3.0',
  runtime: 'DotNet',
  packageSha256: 'cd'.repeat(32),
};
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
          <section className="panel" aria-label="Module details">
            <ModulePanel module={module} configurations={[]} onClose={() => {}} />
          </section>
        </div>
      </div>
    </main>
  </div>,
);

// The package hash lives in the collapsed technical section; it is opened so its wrapping stays under the check.
const open = window.setInterval(() => {
  const technical = document.querySelector<HTMLDetailsElement>('.module-panel details');
  if (!technical) return;
  window.clearInterval(open);
  technical.open = true;
}, 50);
