import { useRef } from 'react';
import { createRoot } from 'react-dom/client';
import { AdaptersPanel } from '../../src/views/AdaptersPanel';
import { useSplitPaneViewport } from '../../src/components/useSplitPaneViewport';
import '@fontsource/roboto/latin-400.css';
import '../../src/tokens.css';
import '../../src/styles.css';
import '../../src/views/splitLayout.css';

// Synthetic descriptor fixtures exercise the actual page; no provider or authenticated API is called.
const groupNames = ['Surveillance data', 'Well configuration data', 'Well trend data', 'Setpoints'];
const limits = { maximumQuantities: 1, maximumValueBytes: 65536, maximumReplyBytes: 262144, timeoutSeconds: 6 };
// What the page's response check requires of every read, though the page shows none of it.
const fields = [{ name: 'value', dataType: 'decimal|null', required: true, description: 'A source engineering value.' }];
const declared = { description: 'A bounded read from the selected source.', timestampSemantics: 'Original source timestamp in UTC.',
  qualitySemantics: 'Original source reliability.', request: { id: 'engineering.current-request/v1', fields }, response: { id: 'engineering.value/v1', fields } };
// Eight groups of five readings, each with its current and its history read as two operations, as ForeSite declares them.
const operations = Array.from({ length: 40 }, (_, index) => [
  { ...declared, key: `current.${index}`, displayName: `Current measurement ${index + 1}`, quantity: `MeasurementWithALongProviderName${index + 1}`,
    unit: index % 3 === 0 ? 'bbl/d' : null, appliesTo: index % 2 === 0 ? ['class0', 'class1', 'class2'] : [], resourceKind: 'fixture.well',
    capability: 'CurrentData', capabilityId: index % 10 === 9 ? 'engineering.setpoint' : 'engineering.current', contractVersion: '1.0', effect: 'ReadOnly', limits },
  { ...declared, key: `history.${index}`, displayName: `History of measurement ${index + 1}`, quantity: `MeasurementWithALongProviderName${index + 1}`,
    resourceKind: 'fixture.well', capability: 'HistoricalData', capabilityId: 'engineering.history', contractVersion: '1.0', effect: 'ReadOnly',
    limits: { ...limits, maximumWindowDays: 31, maximumSamples: 2000 } },
]).flat();
// A lookup the adapter makes for itself, which no module can declare, so the page must leave it out.
operations.push({ ...declared, key: 'lookup', displayName: 'Applicable quantities', quantity: 'ApplicableQuantities', unit: null, appliesTo: [],
  resourceKind: 'fixture.well', capability: 'CurrentData', capabilityId: 'fixture.lookup', contractVersion: '1.0', effect: 'ReadOnly', limits });
const capabilities = Array.from({ length: 8 }, (_, group) => ({ key: `capability.${group}`, displayName: groupNames[group] ?? `Example group ${group + 1}`,
  description: 'Adapter-owned reading group; synthetic layout fixture.', contractVersion: '1.0',
  operationKeys: [...Array.from({ length: 5 }, (_, item) => [`current.${group * 5 + item}`, `history.${group * 5 + item}`]).flat(), ...(group === 0 ? ['lookup'] : [])] }));
const originalFetch = window.fetch.bind(window);
window.fetch = async (resource, init) => {
  const path = String(resource);
  const json = (body: unknown) => new Response(JSON.stringify(body), { headers: { 'content-type': 'application/json' } });
  if (path === '/api/v1/connections/adapter-operations') return json([
    { adapterKey: 'fixture', displayName: 'Synthetic adapter', description: 'Responsive reference fixture for what a module can read.', operations, capabilities,
      authorable: true, descriptionVersion: 2, servesSetpoints: true,
      externalSources: [{ key: 'model', displayName: 'Engineering model service with a long name' }],
      assetTypes: [{ resourceKind: 'fixture.well', singular: 'well', plural: 'wells', classification: { attributeKey: 'lift', label: 'Lift type',
        classes: Array.from({ length: 6 }, (_, index) => ({ key: `class${index}`, displayName: `Artificial lift method ${index + 1}` })) } },
      { resourceKind: 'fixture.tank', singular: 'tank', plural: 'tanks', classification: null }],
      readFailures: [{ code: 'FIXTURE_READING_HAS_NO_VALUE_FOR_THIS_ASSET_TODAY', meaning: 'NoValue', platform: false },
        { code: 'FIXTURE_READING_NOT_SERVED', meaning: 'NotServed', platform: false },
        { code: 'EXECUTION_INPUT_HISTORY_EMPTY', meaning: 'NoValue', platform: true }] },
  ]);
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
  const page = () => ({
    mode, viewport: window.innerWidth, viewportClient: document.documentElement.clientWidth,
    documentWidth: document.documentElement.scrollWidth, bodyWidth: document.body.scrollWidth,
    pageBodyClient: document.querySelector('.page-body')!.clientWidth, pageBodyScroll: document.querySelector('.page-body')!.scrollWidth,
    downloadVisible: visible(document.querySelector('.operation-controls a[download]')),
    // Every section of the one view is on the page: there are no tabs to choose between.
    tabCount: document.querySelectorAll('.adapter-description [role="tab"]').length,
  });
  const report = (value: object) => { document.getElementById('visual-report')!.textContent = 'VISUAL_REPORT:' + JSON.stringify(value) + ':END'; };
  if (mode === 'overview') {
    const summary = document.querySelector<HTMLElement>('.adapter-summary .detail-facts');
    if (!summary) return;
    report({ ...page(), container: summary.closest('.panel')!.getBoundingClientRect().width, overviewVisible: visible(summary),
      factCount: summary.querySelectorAll(':scope > div').length });
    return;
  }
  if (mode === 'failures') {
    const failures = document.querySelector<HTMLDetailsElement>('.adapter-description details');
    if (!failures) return;
    if (!failures.open) { failures.open = true; return; }
    const table = failures.querySelector('table');
    if (!table) return;
    report({ ...page(), container: failures.closest('.panel')!.getBoundingClientRect().width, failuresVisible: visible(table),
      failureRows: table.querySelectorAll('tbody tr').length });
    return;
  }
  const layout = document.querySelector<HTMLElement>('.adapter-operations');
  const browse = document.querySelector<HTMLElement>('.split-browse');
  const inspector = document.querySelector<HTMLElement>('.split-selected');
  const rows = [...document.querySelectorAll<HTMLElement>('.split-results li')];
  if (!layout || !browse || !inspector || rows.length === 0) return;
  if (!listOnly && layout.dataset.hasSelection !== 'true') { rows[0].querySelector('button')?.click(); return; }
  const rect = (element: HTMLElement) => {
    const box = element.getBoundingClientRect();
    return { left: box.left, right: box.right, top: box.top, bottom: box.bottom };
  };
  const selected = browse.querySelector<HTMLElement>('[data-selected="true"]');
  const other = browse.querySelector<HTMLElement>('[data-selected="false"]');
  const table = inspector.querySelector<HTMLElement>('.adapter-readings table');
  report({
    ...page(),
    rowDisplay: getComputedStyle(rows[0].querySelector('button')!).display,
    // A reading's current and history reads are one row, and a read no module can declare is not listed.
    readingRows: table?.querySelectorAll('tbody tr').length ?? 0,
    readingNames: [...(table?.querySelectorAll('tbody th') ?? [])].map(cell => cell.textContent).join('|'),
    container: layout.getBoundingClientRect().width, browseVisible: visible(browse), inspectorVisible: visible(inspector),
    detailVisible: visible(table), selectedOperation: inspector.querySelector('h2')?.textContent,
    backVisible: visible(inspector.querySelector('.split-back')), selectedRowVisible: visible(selected),
    selectedRowColor: selected ? getComputedStyle(selected).backgroundColor : '', otherRowColor: other ? getComputedStyle(other).backgroundColor : '',
    detailOverflow: getComputedStyle(inspector).overflowY, browseOverflow: getComputedStyle(browse).overflowY,
    browseRect: rect(browse), inspectorRect: rect(inspector),
    adapterSelected: document.querySelector<HTMLSelectElement>('.operation-controls select')?.value,
    adapterSelectorBackground: getComputedStyle(document.querySelector<HTMLSelectElement>('.operation-controls select')!).backgroundColor,
    adapterSelectorText: getComputedStyle(document.querySelector<HTMLSelectElement>('.operation-controls select')!).color,
    adapterSelectorBottom: document.querySelector<HTMLSelectElement>('.operation-controls select')!.getBoundingClientRect().bottom,
    adapterRefreshBottom: document.querySelector<HTMLButtonElement>('.operation-controls button')!.getBoundingClientRect().bottom,
  });
}, 120);
