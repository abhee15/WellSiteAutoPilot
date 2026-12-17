const { run } = require('../lib/cdp');
run('55-recommendation-review', async (page, ctx) => {
  await ctx.go('#recommendations'); await ctx.pause(2500);
  let t = await page.locator('main').innerText();
  ctx.check('recs/awaiting-count-2', /Awaiting\s*\n?\s*2/.test(t), '');
  ctx.check('recs/kill-switch-blocks-commands', /Commands blocked: deployment control is off/.test(t), '');
  const runSel = page.locator('select', {has: page.locator('option', {hasText:/Run [0-9a-f]{8}/})}).first();
  const opts = await runSel.locator('option').evaluateAll(o=>o.map(x=>x.value));
  const assets = new Set();
  for (const v of opts) {
    await runSel.selectOption(v); await ctx.pause(3500); t = await page.locator('main').innerText();
    const row = t.slice(t.indexOf('STATUS'), t.indexOf('STATUS')+400).replace(/\n+/g,' | '); console.log(v.slice(0,8), row);
    const m = row.match(/RPOC-\d+/); if (m) assets.add(m[0]);
    ctx.check('recs/run '+v.slice(0,8)+' has a pending change', /Awaiting decision/.test(row) && /spm/i.test(row), row.slice(0,120));
  }
  ctx.check('recs/both MEIN wells get a recommendation', assets.size===2, [...assets].join(','));
  await page.getByRole('button',{name:'Review'}).first().click(); await ctx.pause(2000);
  t = await page.locator('main').innerText(); console.log('--- review\n', t.slice(0,3000).replace(/\n+/g,' | '));
  console.log(await page.getByRole('button').allInnerTexts()); await ctx.shot('review-open'); await page.getByRole('button',{name:'Cancel'}).click();
});

