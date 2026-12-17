const { run } = require('../lib/cdp');
run('10-discard-orphan', async (page, ctx) => {
  await page.goto(ctx.base + '/#authoring'); await page.waitForLoadState('networkidle'); await ctx.pause(3000);
  await page.getByText(/^Not started/).first().click(); await ctx.pause(1200);
  await page.getByRole('button',{name:/^Discard/}).first().click(); await ctx.pause(1000);
  console.log(await page.getByRole('button').allInnerTexts());
  await page.getByRole('button',{name:'Discard draft'}).click(); await ctx.pause(2000); const t=await page.locator('main').innerText(); ctx.check('orphan-gone', /Not started \(0\)/.test(t), t.match(/Not started \(\d+\)/)?.[0]);
  await ctx.shot('discard-confirm');
});

