// Shared helper for the regression steps: attaches to the visible Chrome (remote debugging port 9222),
// runs one step against the app page, records console errors and failed requests, and detaches.
const path = require('path');
const fs = require('fs');
const { chromium } = require(path.join(process.env.APPDATA, 'npm', 'node_modules', 'playwright'));

const root = path.join(__dirname, '..');
const shots = path.join(root, 'results', 'shots');
fs.mkdirSync(shots, { recursive: true });

exports.base = process.env.WSA_BASE_URL || 'http://localhost:5080';
exports.pause = (ms) => new Promise((r) => setTimeout(r, ms));

// Each step returns checks through ctx.check(id, ok, detail); the runner prints one PASS/FAIL line per check
// and appends it to results/<date>.jsonl so a run leaves a complete record.
exports.run = async (stepName, fn) => {
  const browser = await chromium.connectOverCDP('http://localhost:9222');
  const context = browser.contexts()[0];
  const page = context.pages().find((p) => p.url().includes('localhost:5080')) ?? context.pages()[0] ?? (await context.newPage());
  const problems = [];
  page.on('console', (m) => { if (m.type() === 'error') problems.push(`console: ${m.text().slice(0, 300)}`); });
  page.on('pageerror', (e) => problems.push(`pageerror: ${String(e).slice(0, 300)}`));
  page.on('response', (r) => { if (r.status() >= 500) problems.push(`HTTP ${r.status()} ${r.request().method()} ${r.url().slice(0, 200)}`); });
  const log = path.join(root, 'results', `${new Date().toISOString().slice(0, 10)}.jsonl`);
  const ctx = {
    base: exports.base,
    pause: exports.pause,
    // Opens a page and dismisses the unsaved-changes guard if a previous step left an editor open.
    go: async (hash) => {
      await page.goto(exports.base + '/' + hash);
      await page.waitForLoadState('networkidle');
      await exports.pause(2000);
      const leave = page.getByRole('button', { name: 'Leave without saving' });
      if (await leave.count()) {
        await leave.click();
        await exports.pause(1500);
        const target = hash.replace(/^#/, '');
        await page.evaluate((h) => { location.hash = h; }, '#' + target);
        await exports.pause(2000);
      }
    },
    shot: async (name) => page.screenshot({ path: path.join(shots, `${stepName}-${name}.png`) }),
    check: (id, ok, detail = '') => {
      console.log(`${ok ? 'PASS' : 'FAIL'} ${id}${detail ? ' - ' + detail : ''}`);
      fs.appendFileSync(log, JSON.stringify({ step: stepName, id, ok, detail, at: new Date().toISOString() }) + '\n');
    },
  };
  try {
    await fn(page, ctx);
  } finally {
    const unique = [...new Set(problems)];
    ctx.check(`${stepName}/no-client-errors`, unique.length === 0, unique.slice(0, 5).join(' | '));
    await browser.close();
  }
};
