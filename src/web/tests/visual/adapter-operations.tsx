import { useRef } from 'react';
import { createRoot } from 'react-dom/client';
import { AdaptersPanel } from '../../src/views/AdaptersPanel';
import { useSplitPaneViewport } from '../../src/components/useSplitPaneViewport';
import '@fontsource/roboto/latin-400.css';
import '../../src/tokens.css';
import '../../src/styles.css';
import '../../src/views/splitLayout.css';

// Synthetic descriptor fixtures exercise the actual explorer; no provider or authenticated API is called.
const fields = Array.from({ length: 30 }, (_, index) => ({ name: `measurement${index}`, dataType: 'decimal|null', required: true,
  description: 'A source engineering value, preserving its original timestamp, unit and reliability.' }));
const operations = Array.from({ length: 40 }, (_, index) => ({ key: `current.${index}`, displayName: `Current measurement ${index + 1}`,
  description: 'A bounded read from the selected source.', capability: 'CurrentData', capabilityId: 'engineering.current', contractVersion: '1.0', effect: 'ReadOnly',
  request: { id: 'engineering.current-request/v1', fields }, response: { id: 'engineering.value/v1', fields },
  timestampSemantics: 'Original source timestamp in UTC.', qualitySemantics: 'Original source reliability.',
  limits: { maximumQuantities: 1, maximumValueBytes: 65536, maximumReplyBytes: 262144, timeoutSeconds: 6 },
  documentation: { invocation: '// Integration Gateway: ICurrentDataProvider provider\nvar result = await provider.GetCurrentAsync("101", "PumpFillage", cancellationToken);',
    executionBoundary: 'Typed adapter interface inside the Integration Gateway. Modules receive authorized inputs through the runtime.',
    requestExampleJson: JSON.stringify({ externalId: '101', quantity: 'PumpFillage' }, null, 2),
    responseExampleJson: JSON.stringify({ quantity: 'PumpFillage', value: 62.5, unit: '%', timestampUtc: '2026-01-15T12:00:00Z', quality: 'Unknown', source: 'synthetic:layout-example' }, null, 2) }
}));
const capabilities = operations.map((operation, index) => ({ key: `capability.${index}`, displayName: ['Surveillance data', 'Well configuration data', 'Well trend data', 'Card data'][index] ?? `Example capability ${index + 1}`,
  description: 'Adapter-owned typed data capability; synthetic layout fixture.', contractVersion: '1.0', operationKeys: [operation.key] }));
const originalFetch = window.fetch.bind(window);
window.fetch = async (resource, init) => {
  const path = String(resource);
  const json = (body: unknown) => new Response(JSON.stringify(body), { headers: { 'content-type': 'application/json' } });
  if (path === '/api/v1/connections/adapter-operations') return json([
    { adapterKey: 'fixture', displayName: 'Synthetic adapter', description: 'Responsive capability reference fixture.', operations, capabilities,
      authorable: true, descriptionVersion: 2, minimumScheduleSeconds: 60, servesSetpoints: true,
      externalSources: [{ key: 'model', displayName: 'Engineering model service with a long name' }],
      assetTypes: [{ resourceKind: 'fixture.well', singular: 'well', plural: 'wells', classification: { attributeKey: 'lift', label: 'Lift type',
        classes: Array.from({ length: 6 }, (_, index) => ({ key: `class${index}`, displayName: `Artificial lift method ${index + 1}` })) } },
      { resourceKind: 'fixture.tank', singular: 'tank', plural: 'tanks', classification: null }],
      readFailures: [{ code: 'FIXTURE_READING_HAS_NO_VALUE_FOR_THIS_ASSET_TODAY', meaning: 'NoValue', platform: false },
        { code: 'EXECUTION_INPUT_HISTORY_EMPTY', meaning: 'NoValue', platform: true }] },
  ]);
  if (path === '/api/v1/connections/adapters') return json([{ key: 'fixture', displayName: 'Synthetic adapter', description: 'Fixture',
    settingsVersion: 1, capabilities: [], canDiscover: true, groupingFields: [{ key: 'lift', label: 'Lift type' }], assetNoun: { singular: 'well', plural: 'wells' },
    fields: [{ key: 'baseUrl', label: 'Server address', helpText: 'Where the provider listens.', kind: 'Url', required: true, maxLength: 256 }],
    commands: [{ name: 'setpoint', displayName: 'Change a setpoint', description: 'Writes one controller setpoint.', quantity: 'Setpoint', unit: null,
      valueKind: 'Number', verification: 'ReadBack', readbackQuantity: 'Setpoint' }] }]);
  if (path === '/api/v1/connections') return json(Array.from({ length: 4 }, (_, index) => ({ id: `00000000-0000-4000-8000-00000000000${index}`,
    name: `Field connection with a long descriptive name ${index + 1}`, adapterKey: 'fixture', settingsVersion: 1, settings: {}, isEnabled: true,
    revision: 1, createdAtUtc: '2026-12-01T00:00:00Z', updatedAtUtc: '2026-12-01T00:00:00Z', lastTest: null, lastTestIsCurrent: false, hasImports: false })));
  return originalFetch(resource, init);
};
const params = new URLSearchParams(window.location.search);
const mode = params.get('mode') ?? 'selected';
const listOnly = mode === 'list';
function App() {
  const main = useRef<HTMLElement>(null);
  useSplitPaneViewport(main);
  return <div className={params.get('nav') === 'expanded' ? 'app-shell' : 'app-shell nav-collapsed'}>
    <aside className="navigation" aria-label="Primary navigation"><div className="product-mark"><strong>WS</strong></div>
      <nav aria-label="Sections"><a href="#connections" aria-current="page">Connections</a></nav></aside>
    <main className="content" ref={main}><header className="page-header"><h1>Adapter operations</h1></header>
      <div className="page-body"><AdaptersPanel /></div></main>
  </div>;
}
createRoot(document.getElementById('root')!).render(<App />);
window.setInterval(() => {
  const visible = (element: Element | null) => !!element && getComputedStyle(element).display !== 'none' && element.getBoundingClientRect().width > 0 && element.getBoundingClientRect().height > 0;
  const sectionTab = (label: string) => [...document.querySelectorAll<HTMLButtonElement>('.adapter-description button[role="tab"]')]
    .find(button => button.textContent === label);
  if (mode === 'overview') {
    const overview = document.querySelector<HTMLElement>('.adapter-summary');
    if (!overview || !overview.querySelector('a[href^="#connections/"]')) return;
    const tabs = document.querySelector<HTMLElement>('.adapter-description [role="tablist"]');
    document.getElementById('visual-report')!.textContent = 'VISUAL_REPORT:' + JSON.stringify({
      mode, viewport: window.innerWidth, viewportClient: document.documentElement.clientWidth,
      documentWidth: document.documentElement.scrollWidth, bodyWidth: document.body.scrollWidth,
      pageBodyClient: document.querySelector('.page-body')!.clientWidth, pageBodyScroll: document.querySelector('.page-body')!.scrollWidth,
      container: overview.getBoundingClientRect().width, overviewVisible: visible(overview),
      factCount: overview.querySelectorAll('.detail-facts > div').length, tabsRight: tabs?.getBoundingClientRect().right ?? Infinity,
      downloadVisible: visible(document.querySelector('.operation-controls a[download]')),
    }) + ':END';
    return;
  }
  // The reading groups are on the Readings tab, and the Gateway contracts in its folded developer section.
  const readings = sectionTab('Readings');
  if (readings && readings.getAttribute('aria-selected') !== 'true') { readings.click(); return; }
  const developers = document.querySelector<HTMLDetailsElement>('.adapter-readings details');
  if (!listOnly && developers && !developers.open) { developers.open = true; return; }
  const layout = document.querySelector<HTMLElement>('.adapter-operations');
  const browse = document.querySelector<HTMLElement>('.split-browse');
  const inspector = document.querySelector<HTMLElement>('.split-selected');
  const rows = [...document.querySelectorAll<HTMLElement>('.split-results li')];
  if (!layout || !browse || !inspector || rows.length === 0) return;
  if (!listOnly && (layout.dataset.hasSelection !== 'true' || !inspector.querySelector('.split-type-detail'))) { rows[0].querySelector('button')?.click(); return; }
  const tabLabel = mode === 'examples' ? 'API and examples' : 'Contracts';
  const tab = [...inspector.querySelectorAll('button[role="tab"]')].find(button => button.textContent === tabLabel);
  if (!listOnly && tab?.getAttribute('aria-selected') !== 'true') {
    tab?.click(); return;
  }
  const rect = (element: HTMLElement) => {
    const box = element.getBoundingClientRect();
    return { left: box.left, right: box.right, top: box.top, bottom: box.bottom };
  };
  const selected = browse.querySelector<HTMLElement>('[data-selected="true"]');
  const other = browse.querySelector<HTMLElement>('[data-selected="false"]');
  document.getElementById('visual-report')!.textContent = 'VISUAL_REPORT:' + JSON.stringify({
    mode, viewport: window.innerWidth, viewportClient: document.documentElement.clientWidth,
    documentWidth: document.documentElement.scrollWidth, bodyWidth: document.body.scrollWidth,
    pageBodyClient: document.querySelector('.page-body')!.clientWidth, pageBodyScroll: document.querySelector('.page-body')!.scrollWidth,
    rowDisplay: getComputedStyle(rows[0].querySelector('button')!).display,
    // The contract tables are the Gateway's, folded under "For adapter developers" below the readings.
    fieldNameCase: inspector.querySelector('details tbody th') ? getComputedStyle(inspector.querySelector('details tbody th')!).textTransform : null,
    contractWidth: inspector.querySelector('details table')?.getBoundingClientRect().width ?? 0,
    container: layout.getBoundingClientRect().width, browseVisible: visible(browse), inspectorVisible: visible(inspector),
    exampleVisible: visible(inspector.querySelector('pre')), detailVisible: visible(inspector.querySelector('.split-type-detail')), selectedOperation: inspector.querySelector('h2')?.textContent,
    backVisible: visible(inspector.querySelector('.split-back')), selectedRowVisible: visible(selected),
    selectedRowColor: selected ? getComputedStyle(selected).backgroundColor : '', otherRowColor: other ? getComputedStyle(other).backgroundColor : '',
    detailOverflow: getComputedStyle(inspector).overflowY, browseOverflow: getComputedStyle(browse).overflowY,
    browseRect: rect(browse), inspectorRect: rect(inspector),
    adapterSelected: document.querySelector<HTMLSelectElement>('.operation-controls select')?.value,
    adapterSelectorBackground: getComputedStyle(document.querySelector<HTMLSelectElement>('.operation-controls select')!).backgroundColor,
    adapterSelectorText: getComputedStyle(document.querySelector<HTMLSelectElement>('.operation-controls select')!).color,
    adapterSelectorBottom: document.querySelector<HTMLSelectElement>('.operation-controls select')!.getBoundingClientRect().bottom,
    adapterRefreshBottom: document.querySelector<HTMLButtonElement>('.operation-controls button')!.getBoundingClientRect().bottom,
  }) + ':END';
}, 120);
