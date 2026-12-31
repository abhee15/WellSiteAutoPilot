// Assigns an approved module to a view, validates, activates in Shadow and runs it once.
// Env: MOD (module name in the picker), VIEW (view name), CFG (configuration name).
const { run } = require('../lib/cdp');
const { MOD, VIEW, CFG } = process.env;
const detail = async (page) => ((await page.locator('main').innerText()).split('Configuration details')[1] || '').replace(/\n+/g, ' | ');
run('61-deploy ' + CFG, async (page, ctx) => {
  await ctx.go('#assets'); await ctx.pause(2000);
  await page.locator('select').first().selectOption({ label: await page.locator('option', { hasText: VIEW }).first().innerText() }); await ctx.pause(1500);
  await page.getByRole('link', { name: 'Assign logic' }).click(); await ctx.pause(3000);
  const sel = page.getByLabel(/^Approved module version/);
  const label = (await sel.locator('option').allInnerTexts()).find((o) => o.startsWith(MOD + ' '));
  ctx.check(CFG + '/module-offered', !!label, label || 'not offered');
  if (!label) return;
  await sel.selectOption({ label }); await ctx.pause(2500);
  await page.getByLabel(/^Configuration name/).fill(CFG); await ctx.pause(800);
  await page.getByRole('button', { name: 'Save draft' }).click(); await ctx.pause(4000);
  let t = await page.locator('main').innerText();
  ctx.check(CFG + '/saved-draft', t.includes(CFG) && !/error|failed/i.test(t.slice(0, 400)), t.slice(0, 300).replace(/\n+/g, ' | '));
  await ctx.go('#logic'); await ctx.pause(2000);
  const b = page.getByRole('button', { name: CFG });
  if (!(await b.count())) await page.getByRole('button', { name: new RegExp('^' + MOD.replace(/[()]/g, '\\$&') + '(?! -)') }).first().click();
  await ctx.pause(800); await b.first().click(); await ctx.pause(2000);
  await page.getByText('Revisions', { exact: true }).first().click().catch(() => {}); await ctx.pause(800);
  await page.getByRole('button', { name: 'Validate revision 1' }).click(); await ctx.pause(5000);
  ctx.check(CFG + '/validated', /Revision validated/.test(await detail(page)), (await detail(page)).slice(0, 200));
  await page.getByRole('button', { name: /Review activation/ }).click(); await ctx.pause(1000);
  await page.getByRole('button', { name: 'Activate reviewed revision' }).click(); await ctx.pause(4000);
  ctx.check(CFG + '/live', /is live in Shadow mode/.test(await detail(page)), (await detail(page)).slice(0, 200));
  await page.getByRole('button', { name: /Run active revision/ }).click(); await ctx.pause(1000);
  await page.getByRole('button', { name: 'Review shadow run' }).click(); await ctx.pause(2000);
  await page.getByRole('button', { name: /Run reviewed shadow revision/ }).click(); await ctx.pause(25000);
  t = await detail(page);
  console.log(CFG, '=>', t.slice(0, 1800));
  ctx.check(CFG + '/shadow-ran', /Completed|Succeeded/.test(t), '');
});

