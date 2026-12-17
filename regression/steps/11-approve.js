const { run } = require('../lib/cdp');
const { open } = require('./07-tests-panel');
run('11-approve', async (page, ctx) => {
  await open(page, ctx);
  const sub = page.getByRole('button',{name:'Submit for review'});
  await sub.click(); await ctx.pause(3500);
  let t = await page.locator('main').innerText();
  ctx.check('resubmitted', /Submitted as revision/.test(t), t.match(/Submitted[^\n]*/)?.[0]||'');
  await page.getByRole('link',{name:'Open for review'}).click().catch(async()=>page.getByRole('button',{name:'Open for review'}).click()); await ctx.pause(3000);
  await ctx.shot('review-page');
  console.log((await page.locator('label').allInnerTexts()).filter(x=>x), await page.getByRole('button').allInnerTexts());
  await page.getByLabel(/Approval reason/).fill('Regression: reviewed rules and the two kept scenarios');
  await page.getByRole('button',{name:'Approve module'}).click(); await ctx.pause(4000);
  t = await page.locator('main').innerText();
  ctx.check('approved', /Module approved|approved/i.test(t), t.match(/[^\n]*pproved[^\n]*/)?.[0]||'');
  await ctx.shot('approved');
});
