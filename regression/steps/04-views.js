const { run } = require('../lib/cdp');
const views = [['RT view MEINWESSWKS6','MEINWESSWKS6',['RPOC-00007','RPOC-00009']],['RT view USDCFSTAPPTS010','USDCFSTAPPTS010',['AEPOC2','AR-ESP4']]];
run('04-views', async (page, ctx) => {
  for (const [name, conn, wells] of views) {
    await page.goto(ctx.base + '/#assets'); await page.waitForLoadState('networkidle'); await ctx.pause(2000);
    if (await page.getByRole('button',{name:'Create view'}).count()===0) throw new Error('no create'); const ex=await page.locator('option',{hasText:name}).count(); if(ex){ctx.check(name+'/already-exists-skip',true,'');continue;} await page.getByRole('button',{name:'Create view'}).click(); await ctx.pause(800);
    await page.getByLabel(/^View name/).fill(name);
    await page.locator('select').filter({has: page.locator('option',{hasText:conn})}).first().selectOption({label: (await page.locator('option',{hasText:conn}).first().innerText())});
    await ctx.pause(2000);
    await page.getByRole('button',{name:'Select all wells in this connection'}).click(); await ctx.pause(800);
    const sel = await page.getByText(/Selected wells \(\d+\)/).innerText();
    ctx.check(name+'/selected-count', sel.includes('('+wells.length+')'), sel);
    await page.getByRole('button',{name:'Save view'}).click(); await ctx.pause(2500);
    await page.reload(); await page.waitForLoadState('networkidle'); await ctx.pause(2500);
    const opts = await page.locator('select').filter({has: page.locator('option',{hasText:'Default hierarchy'})}).first().locator('option').allInnerTexts();
    ctx.check(name+'/persisted-after-reload', opts.some(o=>o.includes(name)), opts.join(' | '));
    await page.locator('select').filter({has: page.locator('option',{hasText:'Default hierarchy'})}).first().selectOption({label: (await page.locator('option',{hasText:name}).first().innerText())}); await ctx.pause(2500);
    const tree = await page.locator('main').innerText();
    ctx.check(name+'/shows-only-its-wells', wells.every(w=>tree.includes(w)) && !tree.includes(conn==='MEINWESSWKS6'?'AEPOC2':'RPOC-00007'), '');
    await ctx.shot('view-'+conn);
  }
});


