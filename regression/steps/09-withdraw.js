const { run } = require('../lib/cdp');
const { open } = require('./07-tests-panel');
run('09-withdraw', async (page, ctx) => {
  await open(page, ctx);
  let t = await page.locator('main').innerText();
  await ctx.shot('editor-name-warning'); ctx.check('own-name-warning-absent-in-editor', !/You already have a module called/.test(t), t.match(/You already have[^\n]*/)?.[0]||'');
  const w = page.getByRole('button',{name:'Withdraw from review'});
  ctx.check('withdraw-offered', await w.count()>0, '');
  await w.click(); await ctx.pause(1200); await page.getByRole('button',{name:'Withdraw',exact:true}).click(); await ctx.pause(3000); await ctx.shot('withdrawn');
  t = await page.locator('main').innerText();
  console.log(t.match(/[^\n]*[Ww]ithdr[^\n]*/g));
  ctx.check('submit-available-again', await page.getByRole('button',{name:'Submit for review'}).count()>0, '');
});

