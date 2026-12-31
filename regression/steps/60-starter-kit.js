// Builds a module from a starter kit (env KIT = part of the sample title), runs its scenarios, submits and approves it.
const { run } = require('../lib/cdp');
const KIT = process.env.KIT;
run('60-starter-kit ' + KIT, async (page, ctx) => {
  await ctx.go('#authoring/starter-kits'); await ctx.pause(3000);
  await page.getByRole('button', { name: new RegExp(KIT) }).click(); await ctx.pause(2500);
  const start = page.getByRole('button', { name: /^Start with these/ });
  if (await start.count()) { await start.first().click(); await ctx.pause(4000); }
  ctx.check('kit/draft-opened', /#authoring\/draft/.test(page.url()), page.url());
  const name = (await page.getByLabel('Module name').inputValue().catch(() => '')) || '';
  console.log('MODULE NAME:', name);
  await page.getByRole('button', { name: 'Run all scenarios' }).click(); await ctx.pause(8000);
  let t = await page.locator('main').innerText();
  const res = t.match(/\d+ scenarios? (passed|failed)[^\n]*/)?.[0] || '';
  console.log('SCENARIOS:', res, '| failed count', (t.match(/Failed/g) || []).length);
  ctx.check('kit/scenarios-pass', /passed/.test(res) && !/failed/i.test(res), res);
  await ctx.shot('kit-scenarios-' + KIT.replace(/\W/g, ''));
  const sub = page.getByRole('button', { name: 'Submit for review' });
  ctx.check('kit/submit-enabled', await sub.isEnabled(), t.slice(0, 200).replace(/\n/g, ' | '));
  if (!(await sub.isEnabled())) return;
  await sub.click(); await ctx.pause(4000);
  t = await page.locator('main').innerText();
  ctx.check('kit/submitted', /Submitted/.test(t), t.match(/Submitted[^\n]*/)?.[0] || t.slice(0, 300).replace(/\n/g, ' | '));
  await page.getByRole('link', { name: 'Open for review' }).click().catch(async () => page.getByRole('button', { name: 'Open for review' }).click());
  await ctx.pause(3000);
  await page.getByLabel(/Approval reason/).fill('Starter kit vetting: scenarios pass');
  await page.getByRole('button', { name: 'Approve module' }).click(); await ctx.pause(4000);
  t = await page.locator('main').innerText();
  ctx.check('kit/approved', /approved/i.test(t), t.match(/[^\n]*pproved[^\n]*/)?.[0] || '');
});
