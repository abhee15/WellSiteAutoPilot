const { run } = require('../lib/cdp');
const { open } = require('./07-tests-panel');
run('08-review', async (page, ctx) => {
  await open(page, ctx);
  const sub = page.getByRole('button',{name:'Submit for review'});
  ctx.check('submit-enabled', await sub.isEnabled(), (await page.locator('main').innerText()).slice(100,260).replace(/\n/g,' | '));
  await sub.click(); await ctx.pause(3500);
  let t = await page.locator('main').innerText(); await ctx.shot('submitted');
  ctx.check('submitted-message', /Submitted/.test(t), t.match(/Submitted[^\n]*/)?.[0]||'');
  console.log(await page.getByRole('button').allInnerTexts(), await page.getByRole('link').allInnerTexts());
});
