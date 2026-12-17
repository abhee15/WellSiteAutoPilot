const { run } = require('../lib/cdp');
run('05-filters', async (page, ctx) => {
  await page.goto(ctx.base + '/#assets'); await page.waitForLoadState('networkidle'); await ctx.pause(2500);
  const main = async()=> page.locator('main').innerText();
  const views = page.locator('select').first();
  await views.selectOption({label:'Default hierarchy'}); await ctx.pause(1500);
  const search = page.getByPlaceholder(/Asset name, ID, or type/);
  await search.fill('AEPOC2'); await ctx.pause(1500);
  let t = await main();
  ctx.check('default/search-match', t.includes('AEPOC2') && !t.includes('RPOC-00007') && !t.includes('AR-ESP4'), '');
  await search.fill('zzznomatch'); await ctx.pause(1500); t = await main(); await ctx.shot('search-empty');
  ctx.check('default/search-empty-no-rows', !/AEPOC2|RPOC-0000/.test(t), t.split('\n').slice(-6).join(' | '));
  await search.fill(''); await ctx.pause(800);
  {const b=page.getByRole('button',{name:'Filters'}); if(await b.getAttribute('aria-expanded')!=='true') await b.click(); await ctx.pause(800);}
  const panel = page.locator('.filter-toolbar-panel');
  const conn = panel.locator('select').nth(0);
  await conn.selectOption({index:1}); await ctx.pause(1200); t = await main();
  ctx.check('filter/connection-first', t.includes('RPOC-00007') && !t.includes('AEPOC2'), '');
  await conn.selectOption({index:2}); await ctx.pause(1200); t = await main();
  ctx.check('filter/connection-second', t.includes('AEPOC2') && !t.includes('RPOC-00007'), '');
  await conn.selectOption({index:0}); await ctx.pause(800);
  await panel.locator('select').nth(2).selectOption({label:'Root assets'}); await ctx.pause(1200); t = await main(); await ctx.shot('hier-root');
  ctx.check('filter/root-assets-hides-wells', !t.includes('RPOC-00007'), '');
  await panel.locator('select').nth(2).selectOption({index:0}); await ctx.pause(800);
  await panel.locator('select').nth(1).selectOption({label:'Inactive'}); await ctx.pause(1200); t = await main(); await ctx.shot('status-inactive');
  ctx.check('filter/inactive-empty', !t.includes('RPOC-00007'), '');
  await panel.locator('select').nth(1).selectOption({index:0}); await ctx.pause(800);
  await panel.locator('select').nth(3).selectOption({label:'Newest first'}); await ctx.pause(800);
  // saved filter
  await panel.getByText(/Saved filters \(this browser only\)/).first().click().catch(()=>{});
  await panel.getByRole('textbox').last().fill('RT filter'); await panel.getByRole('button',{name:'Save filter'}).click(); await ctx.pause(1000);
  await page.reload(); await page.waitForLoadState('networkidle'); await ctx.pause(2000);
  {const b=page.getByRole('button',{name:'Filters'}); if(await b.getAttribute('aria-expanded')!=='true') await b.click(); await ctx.pause(800);}
  await page.locator('.filter-toolbar-panel summary').first().click().catch(()=>{}); await ctx.pause(500); const opts = await page.locator('.filter-toolbar-panel select').last().locator('option').evaluateAll(o=>o.map(x=>x.textContent));
  ctx.check('filter/saved-filter-persists', opts.some(o=>o.includes('RT filter')), opts.join(' | '));
});


