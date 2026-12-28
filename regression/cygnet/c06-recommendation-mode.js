const { run } = require('../lib/cdp');
const text = async (page) => ((await page.locator('main').innerText()).split('Configuration details')[1] || '').replace(/\n+/g, ' | ');
run('c06-recommendation-mode', async (page, ctx) => {
  await ctx.go('#logic'); await ctx.pause(1500);
  await page.getByRole('button', { name: 'CygNet idle - 27212' }).first().click(); await ctx.pause(2000);
  await page.getByText('Revisions', { exact: true }).first().click(); await ctx.pause(1000);
  await page.locator('select').filter({ has: page.locator('option', { hasText: 'Revision 2 · Draft' }) }).first().selectOption({ label: 'Revision 2 · Draft' }); await ctx.pause(1200);
  await page.getByRole('button', { name: 'Validate revision 2' }).click(); await ctx.pause(5000);
  let t = await text(page);
  ctx.check('rec/validated', /Revision validated/.test(t), t.slice(0, 600));
  await page.getByRole('button', { name: /Review activation/ }).first().click(); await ctx.pause(1000);
  console.log(await text(page).then((x) => x.slice(0, 1500)));
  await page.getByRole('button', { name: 'Activate reviewed revision' }).click(); await ctx.pause(4000);
  await ctx.go('#logic'); await ctx.pause(1000);
  await page.getByRole('button', { name: 'CygNet idle - 27212' }).first().click(); await ctx.pause(2500);
  t = await text(page);
  ctx.check('rec/live', /is live in Recommendation mode/.test(t), t.slice(0, 1800));
});


