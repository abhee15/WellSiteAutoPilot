// Builds a CygNet fillage review from scratch in Workflow mode, approves it. Env: NAME, POINT.
const { run } = require('../lib/cdp');
const { NAME, POINT } = process.env;
run('62-build-cygnet ' + NAME, async (page, ctx) => {
  await page.goto(ctx.base + '/#authoring'); await page.waitForLoadState('networkidle'); await ctx.pause(2500);
  const lv = page.getByRole('button', { name: 'Leave without saving' });
  if (await lv.count()) { await lv.click(); await ctx.pause(1000); }
  await page.getByText('New module', { exact: true }).first().click(); await ctx.pause(1200);
  await page.getByLabel('Name', { exact: true }).fill(NAME);
  await page.getByLabel('Provider').selectOption({ label: 'CygNet' });
  await page.getByRole('button', { name: 'Create' }).click(); await ctx.pause(3000);
  await page.getByText('Workflow', { exact: true }).first().click(); await ctx.pause(800);
  await page.getByLabel('Module name').fill(NAME);
  await page.getByRole('button', { name: /^Settings/ }).click(); await ctx.pause(500);
  const D = () => page.getByRole('spinbutton', { name: 'Default' });
  for (const [n, v] of [['ReviewLevel', '40'], ['CriticalLevel', '25']]) {
    await page.getByLabel('Name', { exact: true }).last().fill(n);
    await page.getByRole('button', { name: 'Add setting' }).click(); await ctx.pause(700);
    await D().last().fill(v); await page.getByLabel('Unit').last().fill('%');
  }
  await page.getByRole('button', { name: /^Inputs/ }).click(); await ctx.pause(500);
  await page.getByLabel('Source').selectOption({ label: 'Current values' }); await ctx.pause(800);
  await page.getByLabel('Point name').fill(POINT); await page.getByLabel('Unit').fill('%');
  await page.getByRole('button', { name: 'Add', exact: true }).click(); await ctx.pause(1200);
  await page.getByLabel(/Maximum age/).fill('3600');
  const q = POINT;
  await page.getByRole('button', { name: /^Rules/ }).click(); await ctx.pause(600);
  const rules = [['Critical', `${q} < CriticalLevel`, `Fillage {${q}}% is critically low (below {CriticalLevel}%)`, 'FILLAGE_CRITICAL'],
    ['Low', `${q} < ReviewLevel`, `Fillage {${q}}% is below the review level {ReviewLevel}%`, 'FILLAGE_LOW'],
    ['Normal', 'true', `Fillage {${q}}% is normal`, 'FILLAGE_NORMAL']];
  for (const [n, w, r, c] of rules) {
    await page.getByLabel('Name', { exact: true }).last().fill(n); await page.getByLabel('Start from').selectOption({ label: 'Blank rule' });
    await page.getByRole('button', { name: 'Add rule' }).click(); await ctx.pause(1200);
    await page.locator('details').evaluateAll((ds) => ds.forEach((d) => { d.open = true; }));
    await page.getByLabel('When').last().fill(w);
    await page.getByLabel('Outcome', { exact: true }).last().selectOption({ label: 'Report only' }); await ctx.pause(500);
    await page.getByLabel(/^Reason\*?$/).last().fill(r);
    await page.getByLabel(/^Outcome code/).last().fill(c); await ctx.pause(500);
  }
  await page.getByRole('button', { name: 'Save', exact: true }).click(); await ctx.pause(3000);
  for (const [v, exp] of [[10, 'FILLAGE_CRITICAL'], [30, 'FILLAGE_LOW'], [60, 'FILLAGE_NORMAL']]) {
    await page.getByLabel(`${q} (%)`, { exact: true }).fill(String(v));
    await page.getByRole('button', { name: 'Run', exact: true }).click(); await ctx.pause(2500);
    const t = await page.locator('main').innerText(); const i = t.indexOf('Result');
    ctx.check(`scenario ${v}`, t.slice(i, i + 100).includes(exp), t.slice(i, i + 100).replace(/\n+/g, ' | '));
    const k = page.getByRole('button', { name: 'Keep as scenario' }); if (await k.count()) { await k.click(); await ctx.pause(800); }
  }
  await page.getByRole('button', { name: 'Save', exact: true }).click(); await ctx.pause(2500);
  await page.getByRole('button', { name: 'Submit for review' }).click(); await ctx.pause(4000);
  await page.getByRole('link', { name: 'Open for review' }).click().catch(async () => page.getByRole('button', { name: 'Open for review' }).click());
  await ctx.pause(3000);
  await page.getByLabel(/Approval reason/).fill('Built from scratch; scenarios pass');
  await page.getByRole('button', { name: 'Approve module' }).click(); await ctx.pause(4000);
  ctx.check('approved', /approved/i.test(await page.locator('main').innerText()), '');
});
