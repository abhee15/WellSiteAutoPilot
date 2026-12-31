const { run } = require('../lib/cdp');
// Builds a ForeSite module in Flow mode (canvas): add an input and a rule from the canvas panels, then save.
const NAME = 'RT Speed watch Flow';
run('06b-author-flow', async (page, ctx) => {
  await page.goto(ctx.base + '/#authoring'); await page.waitForLoadState('networkidle'); await ctx.pause(2500);
  const lv = page.getByRole('button', { name: 'Leave without saving' });
  if (await lv.count()) { await lv.click(); await ctx.pause(1500); }
  await page.getByText('New module', { exact: true }).first().click(); await ctx.pause(1500);
  await page.getByLabel('Name', { exact: true }).fill(NAME);
  await page.getByLabel('Provider').selectOption({ label: 'ForeSite' });
  await page.getByRole('button', { name: 'Create' }).click(); await ctx.pause(3000);
  await page.getByText('Flow', { exact: true }).first().click(); await ctx.pause(1200);
  await page.getByLabel('Module name').fill(NAME);
  await page.getByRole('button', { name: 'Add an input', exact: true }).click(); await ctx.pause(1000);
  await page.getByLabel('Source').selectOption({ label: 'Current values' }); await ctx.pause(1200);
  await page.getByLabel('Reading').selectOption({ label: 'CurrentSPM (SPM)' }); await ctx.pause(1200);
  await page.getByLabel(/Maximum age/).fill('86400'); await ctx.pause(500);
  ctx.check('flow-input-node', /Input\s*\n?\s*CurrentSPM/.test(await page.locator('main').innerText()), '');
  await page.getByRole('button', { name: 'Add a rule', exact: true }).click(); await ctx.pause(1200);
  await page.getByLabel('Name', { exact: true }).last().fill('SpeedSeen');
  await page.getByLabel('Start from').selectOption({ label: 'Blank rule' });
  await page.getByRole('button', { name: 'Add rule' }).click(); await ctx.pause(1500);
  await page.locator('details').evaluateAll((ds) => ds.forEach((d) => { d.open = true; }));
  await page.getByLabel('When').last().fill('CurrentSPM >= 0');
  await page.getByLabel('Outcome', { exact: true }).last().selectOption({ label: 'Report only' }); await ctx.pause(800);
  await page.getByLabel(/^Reason\*?$/).last().fill('Pump is running at {CurrentSPM} SPM');
  await page.getByLabel(/^Outcome code/).last().fill('SPEED_SEEN'); await ctx.pause(600);
  const save = page.getByRole('button', { name: 'Save', exact: true });
  ctx.check('save-enabled', await save.isEnabled(), (await page.locator('main').innerText()).match(/To save[^\n]*/)?.[0] || '');
  await save.click(); await ctx.pause(3000);
  const t = await page.locator('main').innerText();
  ctx.check('saved', /Saved\./.test(t) && !/Save your changes before/.test(t), t.match(/[^\n]*[Ss]aved[^\n]*/)?.[0] || '');
});
