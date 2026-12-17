const { run } = require('../lib/cdp');
const { open } = require('./07-tests-panel');
run('07b-scenarios', async (page, ctx) => {
  await open(page, ctx);
  await page.getByRole('button',{name:/^Tests/}).click(); await ctx.pause(1000);
  for (const [v, expect] of [[6,/SPEED_SEEN|Report/i],[-1,/no rule|nothing|No rule|did not/i]]) {
    await page.getByLabel('CurrentSPM (SPM)',{exact:true}).fill(String(v));
    await page.getByRole('button',{name:'Run',exact:true}).click(); await ctx.pause(2500);
    const t = await page.locator('main').innerText(); const i = t.indexOf('Result');
    const r = t.slice(i, i+400).replace(/\n+/g,' | ');
    ctx.check('scenario SPM='+v, i>=0 && expect.test(r), r.slice(0,250));
    await ctx.shot('scn-'+v);
    const keep = page.getByRole('button',{name:'Keep as scenario'});
    if (await keep.count()) { await keep.click(); await ctx.pause(1000); }
  }
  await page.getByRole('button',{name:'Save',exact:true}).click(); await ctx.pause(2500);
  console.log((await page.getByRole('button',{name:/^Tests/}).innerText()).replace(/\n/g,' '));
});
