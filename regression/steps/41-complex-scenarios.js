const { run } = require('../lib/cdp');
const NAME='RT Complex logic';
run('41-complex-scenarios', async (page, ctx) => {
  await ctx.go('#authoring'); await ctx.pause(2000);
  await page.getByText(NAME).first().click(); await ctx.pause(2500);
  await page.getByRole('button',{name:/^Tests/}).click(); await ctx.pause(1000);
  console.log((await page.locator('main label').allInnerTexts()).filter(x=>x));
  // [SPM, expected outcome code]
  for (const [v, code] of [[-1,'SPM_NEGATIVE'],[15,'HIGH_SPM'],[8,'SPM_OK']]) {
    await page.getByLabel('CurrentSPM (SPM)',{exact:true}).fill(String(v));
    const st = page.getByLabel(/LastSpm/); if (await st.count()) await st.first().fill('5').catch(()=>{});
    await page.getByRole('button',{name:'Run',exact:true}).click(); await ctx.pause(2500);
    const t = await page.locator('main').innerText(); const i = t.indexOf('Result');
    const r = t.slice(i, i+600).replace(/\n+/g,' | ');
    ctx.check('complex/scenario SPM='+v+' -> '+code, i>=0 && r.includes(code), r.slice(0,300));
    await ctx.shot('cx-'+v);
    const keep = page.getByRole('button',{name:'Keep as scenario'});
    if (await keep.count()) { await keep.click(); await ctx.pause(1000); }
  }
  await page.getByRole('button',{name:'Save',exact:true}).click(); await ctx.pause(2500);
  console.log((await page.getByRole('button',{name:/^Tests/}).innerText()).replace(/\n/g,' '));
});
