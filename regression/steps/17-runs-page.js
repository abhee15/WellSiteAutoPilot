const { run } = require('../lib/cdp');
run('17-runs-page', async (page, ctx) => {
  await ctx.go('#overview'); await ctx.pause(1000);
  await page.getByRole('link',{name:'Runs'}).first().click(); await ctx.pause(2500);
  console.log(page.url());
  console.log((await page.locator('main').innerText()).slice(0,2500).replace(/\n+/g,' | '));
  await ctx.shot('runs');
  const f = page.getByRole('button',{name:/Filters/}).first();
  if (await f.count()) { await f.click(); await ctx.pause(800); console.log('FILTERS', (await page.locator('main').innerText()).slice(0,1200).replace(/\n+/g,' | ')); await ctx.shot('runs-filters'); }
});
