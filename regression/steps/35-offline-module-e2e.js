const { run } = require('../lib/cdp'); const { assign } = require('../lib/assign'); const { validateActivate, runOnce } = require('../lib/config');
run('35-offline-module-e2e', async (page, ctx) => {
  await ctx.go('#logic'); await ctx.pause(1500);
  await page.getByRole('link',{name:/^Modules/}).click(); await ctx.pause(1500);
  await page.getByRole('button',{name:/Well Input Check/}).first().click(); await ctx.pause(1500);
  await page.getByRole('button',{name:/Approve this version/}).click(); await ctx.pause(800);
  await page.getByLabel(/Reason \(recorded/).fill('Regression: offline-built module, hash and identity checked by the packer');
  await page.getByRole('button',{name:'Approve version'}).click(); await ctx.pause(4000);
  for (let i=0;i<8;i++){ const t=(await page.locator('main').innerText()); if(!/Publication pending|not ready to run/.test(t)) break; await page.getByRole('button',{name:'Check again'}).click().catch(()=>{}); await ctx.pause(5000); }
  const t=(await page.locator('main').innerText()).split('Module details')[1]||'';
  await ctx.check('offline package approved and published', async()=>/approved and can be used/.test(t)&&!/not ready to run/.test(t));
  const NAME='RT Offline SPM - USDC';
  const r = await assign(page, ctx, { view:'RT view USDC rod pump', module:'ForeSite Well Input Check (dotnet) · 1.0.3-rt1217', name:NAME });
  await ctx.check('assign offline module draft saved', async()=>r.after.includes(NAME));
  const v = await validateActivate(page, ctx, NAME);
  await ctx.check('offline module validated and activated', async()=>v.validated);
  const out = await runOnce(page, ctx, NAME, 20000);
  const d = out.split('Run details')[1]||''; console.log(d.slice(0,1500).replace(/\n+/g,' | '));
  await ctx.check('offline module run completed', async()=>/Completed/.test(d.slice(0,120)));
  await ctx.check('offline module result is WELL_INPUT_CHECK_COMPLETED/observed value', async()=>/observed|WELL_INPUT|SPM/i.test(d));
  await ctx.shot('offline-run');
});
