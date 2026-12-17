const { run } = require('../lib/cdp');
run('04b-view-one-well', async (page, ctx) => {
  await ctx.go('#assets');
  if (await page.locator('option',{hasText:'RT view USDC rod pump'}).count()) { ctx.check('exists-skip', true); return; }
  await page.getByRole('button',{name:'Create view'}).click(); await ctx.pause(800);
  await page.getByLabel(/^View name/).fill('RT view USDC rod pump');
  await page.locator('select').filter({has: page.locator('option',{hasText:'USDCFSTAPPTS010'})}).first().selectOption({label: await page.locator('option',{hasText:'USDCFSTAPPTS010'}).first().innerText()}); await ctx.pause(2000);
  await page.getByPlaceholder('Well name…').fill('AEPOC2'); await ctx.pause(1500);
  await page.getByRole('checkbox',{name:'Select AEPOC2'}).check(); await ctx.pause(500); await page.getByRole('button',{name:'Save view'}).click(); await ctx.pause(2500); await page.reload(); await page.waitForLoadState('networkidle'); await ctx.pause(2000); ctx.check('one-well-view-saved', (await page.locator('option',{hasText:'RT view USDC rod pump'}).count())>0, '');
});

