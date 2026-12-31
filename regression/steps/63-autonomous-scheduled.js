const { run } = require('../lib/cdp'); const { assign } = require('../lib/assign'); const { validateActivate } = require('../lib/config');
const CFG = 'RT Recommend auto - MEIN';
run('63-autonomous-scheduled', async (page, ctx) => {
  const r = await assign(page, ctx, { view: 'RT view MEINWESSWKS6', module: 'RT Recommend SPM · 1.0.0', name: CFG, mode: 'Autonomous', save: false });
  console.log((r.before.match(/[^\n]*Autonomous[^\n]*/g) || []).join(' | '));
  await page.getByLabel('Run this logic').selectOption({ label: 'On a schedule' }); await ctx.pause(800);
  const d = new Date(Date.now() + 90 * 1000); const p = (n) => String(n).padStart(2, '0');
  await page.getByLabel(/^Start date/).fill(`${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}`);
  await page.getByLabel(/^Start time/).fill(`${p(d.getHours())}:${p(d.getMinutes())}`);
  await page.getByLabel(/^Repeat interval/).fill('1');
  await page.getByLabel('Repeat unit').selectOption({ label: 'Hours' });
  const btn = page.getByRole('button', { name: 'Save draft' });
  ctx.check('auto/save-enabled', await btn.isEnabled(), '');
  await btn.click(); await ctx.pause(4000);
  ctx.check('auto/saved', (await page.locator('main').innerText()).includes(CFG), '');
  const v = await validateActivate(page, ctx, CFG);
  console.log('validated', v.validated, (v.text || '').slice(0, 400).replace(/\n+/g, ' | '));
});


