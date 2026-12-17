const { run } = require('../lib/cdp');
run('54-recommendations-page', async (page, ctx) => {
  await ctx.go('#recommendations'); await ctx.pause(2500);
  let t=await page.locator('main').innerText(); console.log(t.slice(0,2000).replace(/\n+/g,' | '));
  await ctx.shot('recs');
  ctx.check('recs/has-recommendation', /VFDMaxSPM|CHANGE_SETPOINT|Slow/i.test(t), '');
  await ctx.go('#operations'); await ctx.pause(2500); t=await page.locator('main').innerText();
  ctx.check('runs/scheduled-run-present', /Scheduled/.test(t) && /RT Recommend scheduled - MEIN/.test(t), '');
  console.log(t.slice(0,1500).replace(/\n+/g,' | '));
});
