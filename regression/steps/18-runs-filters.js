const { run } = require('../lib/cdp');
run('18-runs-filters', async (page, ctx) => {
  await ctx.go('#operations'); await ctx.pause(2000);
  const sels = page.locator('select');
  const pick = async (i,re)=>{
    if (!(await sels.nth(i).isVisible())) { await page.getByRole('button',{name:/Filters/}).first().click(); await ctx.pause(500); }
    const o = await sels.nth(i).locator('option').allInnerTexts();
    await sels.nth(i).selectOption({label:o.find(x=>re.test(x))}); await ctx.pause(1500);
    return (await page.locator('main').innerText());
  };
  const list = t=>t.split('REQUESTED')[1]||'';
  let t = await pick(0,/USDC/); await ctx.shot('conn');
  await ctx.check('connection filter USDC only', async()=>/AEPOC2/.test(list(t)) && !/RPOC-0000/.test(list(t)));
  t = await pick(0,/MEIN/);
  await ctx.check('connection filter MEIN only', async()=>/RPOC-00009/.test(list(t)) && !/AEPOC2/.test(list(t)));
  t = await pick(0,/All connections/);
  t = await pick(1,/RPOC-00007/); await ctx.shot('asset');
  await ctx.check('asset filter', async()=>/RPOC-00007/.test(list(t)) && !/AEPOC2/.test(list(t)));
  t = await pick(1,/All assets/);
  t = await pick(2,/USDC/);
  await ctx.check('configuration filter', async()=>/AEPOC2/.test(list(t)) && !/RPOC-0000/.test(list(t)));
  t = await pick(2,/All configurations/);
  console.log(list(t).slice(0,300).replace(/\n+/g,' | '));
});
