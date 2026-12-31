import { Buffer } from 'node:buffer';
import { join } from 'node:path';
import { writeFileSync } from 'node:fs';
import { root, delay, startVisualBrowser } from './lib/visual-browser.mjs';

const adapters = process.argv.includes('--adapters');
const output = join(root, 'artifacts', adapters ? 'visual-adapter-operations' : 'visual-run-history');
// Headless Chrome command-line windows have a 500 CSS-pixel minimum and a 16-pixel scrollbar
// difference. The shared browser uses CDP viewport emulation, rather than screenshots pretending to be 320px.
const browserSession = await startVisualBrowser(output);
const { channel } = browserSession;
const base = `${browserSession.origin}/tests/visual/${adapters ? 'adapter-operations' : 'run-history'}.html`;
const cases = [
  [1440, 900, 'selected'], [1024, 800, 'selected'], [900, 800, 'selected'],
  [768, 800, 'selected'], [390, 760, 'selected'], [320, 760, 'selected'],
  [390, 760, 'list'], [320, 760, 'list'],
];
// The same history inside a configuration's Activity tab, where the Logic page's details card already frames it.
if (!adapters) cases.push([1440, 900, 'selected', 'logic'], [1024, 800, 'selected', 'logic'], [390, 760, 'selected', 'logic']);
if (adapters) cases.push([1440, 900, 'failures'], [390, 760, 'failures'], [320, 760, 'failures'],
  [1440, 900, 'overview'], [1024, 800, 'overview'], [390, 760, 'overview'], [320, 760, 'overview']);
const problems = [];

try {
  for (const [width, height, mode, host = 'asset'] of cases) {
    const url = `${base}?mode=${mode}${width >= 900 ? '&nav=expanded' : ''}${host === 'logic' ? '&host=logic' : ''}`;
    const name = `${width}/${mode}${host === 'logic' ? '/logic' : ''}`;
    await channel.send('Emulation.setDeviceMetricsOverride', {
      width, height, deviceScaleFactor: 1, mobile: false,
    });
    await channel.send('Page.navigate', { url });
    let result = null;
    for (let attempts = 0; attempts < 80; attempts++) {
      await delay(250);
      const evaluated = await channel.send('Runtime.evaluate', {
        expression: "document.getElementById('visual-report')?.textContent",
        returnByValue: true,
      });
      const value = evaluated.result?.value;
      if (!value?.startsWith('VISUAL_REPORT:') || !value.endsWith(':END')) continue;
      try { result = JSON.parse(value.slice('VISUAL_REPORT:'.length, -':END'.length)); } catch { /* wait for complete report */ }
      if (result?.viewport === width && result.mode === mode && (adapters || result.host === host)) break;
      result = null;
    }
    if (!result) { problems.push(`${name}: no complete layout report from the browser`); continue; }

    const screenshot = await channel.send('Page.captureScreenshot', { format: 'png', captureBeyondViewport: false });
    writeFileSync(join(output, `${name.replaceAll('/', '-')}.png`), Buffer.from(screenshot.data, 'base64'));
    const issue = (condition, message) => { if (condition) problems.push(`${name}: ${message}`); };
    issue(result.documentWidth > result.viewportClient + 2,
      `horizontal document overflow (${result.documentWidth} > usable ${result.viewportClient})`);
    issue(result.bodyWidth > result.viewportClient + 2,
      `body overflows the usable viewport (${result.bodyWidth} > ${result.viewportClient})`);
    issue(result.pageBodyScroll > result.pageBodyClient + 2,
      `page content has horizontal scrolling (${result.pageBodyScroll} > ${result.pageBodyClient})`);
    issue(result.container < 170, `content region too narrow (${result.container}px)`);
    if (!adapters) {
      // One frame per pane: a pane or panel inside another framed one shows two borders whose edges never meet.
      issue(result.nestedFrames.length > 0, `a framed pane sits inside another framed pane: ${result.nestedFrames.join(', ')}`);
      // A code block has a frame on every side or on none, never a single edge.
      for (const sides of result.codeBlockSides) issue(new Set(sides).size !== 1, `a code block's borders differ by side (${sides.join(' ')})`);
      if (mode === 'selected') issue(result.codeBlockSides.length === 0, 'the run\'s raw output block is missing');
    }
    if (host === 'logic') {
      // The Logic card owns the scrolling here (executionHistory.css), so the asset page's pane checks do not apply.
      issue(!result.inspectorVisible || !result.detailVisible, 'selected run inspector is not visible');
      console.log(`${width} × ${height} ${mode} logic:`, JSON.stringify(result));
      continue;
    }
    if (adapters) {
      // One view: every section is on the page, so nothing hides behind a tab, and the adapter file is one press away.
      issue(result.tabCount !== 0, `the adapter page shows ${result.tabCount} tabs; it is one view`);
      issue(!result.downloadVisible, 'Download adapter file is not visible');
    }
    if (adapters && mode === 'overview') {
      issue(!result.overviewVisible, 'what modules are written against is not visible');
      issue(result.factCount < 3, `the summary shows ${result.factCount} facts, expected 3`);
      console.log(`${width} × ${height} ${mode}:`, JSON.stringify(result));
      continue;
    }
    if (adapters && mode === 'failures') {
      issue(!result.failuresVisible, 'what a failed read does to an input is not visible once opened');
      issue(result.failureRows !== 3, `the failures table shows ${result.failureRows} codes, expected 3`);
      console.log(`${width} × ${height} ${mode}:`, JSON.stringify(result));
      continue;
    }
    if (adapters) {
      issue(result.rowDisplay !== 'grid', 'operation list styling is missing');
      issue(!result.adapterSelectorBackground || result.adapterSelectorBackground === 'rgba(0, 0, 0, 0)', 'adapter select lacks a surface background');
      issue(result.adapterSelectorBackground === result.adapterSelectorText, 'adapter select has identical background/text colors');
      if (result.viewport >= 390) issue(Math.abs(result.adapterSelectorBottom - result.adapterRefreshBottom) > 2, 'adapter select and Refresh must share a row at supported widths');
    }
    if (adapters && mode === 'selected') {
      issue(result.readingRows !== 5, `the first group shows ${result.readingRows} readings, expected 5 (one per reading, lookups left out)`);
      issue(result.readingNames.includes('ApplicableQuantities'), 'a read no module can declare is listed');
    }
    if (mode !== 'list') {
      issue(!result.inspectorVisible || !result.detailVisible, 'selected run inspector is not visible');
      issue(!(adapters ? result.selectedOperation : result.selectedRun), 'selected identity is missing');
      if (result.viewport > 900 && (adapters || result.container > 900)) {
        issue(!result.browseVisible, 'history must be visible beside details on wide screens');
        issue(!result.selectedRowVisible, 'selected history row must be highlighted on wide screens');
        issue(result.selectedRowColor === result.otherRowColor, 'selected row lacks visible highlighting');
        issue(result.browseRect?.right > result.inspectorRect?.left + 1, 'history and inspector overlap');
        if (adapters) {
          issue(Math.abs(result.browseRect?.top - result.inspectorRect?.top) > 2, 'adapter panes start at different heights');
          issue(Math.abs(result.browseRect?.bottom - result.inspectorRect?.bottom) > 2, 'adapter panes end at different heights');
        }
        issue(result.detailOverflow !== 'auto', 'inspector body must own its desktop scrolling');
      } else {
        issue(result.browseVisible, 'history pane must yield to details at narrow content widths');
        issue(!result.backVisible, 'Back to run history must be reachable at narrow widths');
      }
    } else {
      issue(!result.browseVisible, 'history pane must be visible after Back');
      issue(result.inspectorVisible, 'inspector must yield to history after Back');
    }
    console.log(`${width} × ${height} ${mode}:`, JSON.stringify(result));
  }
} finally {
  await browserSession.close();
}

if (problems.length) {
  console.error('Responsive run inspector visual checks failed:\n' + problems.map(item => '- ' + item).join('\n'));
  process.exitCode = 1;
} else {
  console.log('Responsive run inspector browser geometry passed. Screenshots:', output);
}
