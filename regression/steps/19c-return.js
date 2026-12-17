const { run } = require('../lib/cdp');
run('19c-return', async (page, ctx) => {
  const ol=page.getByRole('link',{name:'Open for review'}); if(await ol.count()){await ol.click(); await ctx.pause(3000);}
  const conf = page.getByRole('button',{name:'Request changes'});
  console.log('enabled w/o reason?', await conf.isEnabled());
  await page.getByLabel(/Changes needed/).fill('Please add a title to the rule.'); await ctx.pause(400);
  console.log('enabled with reason?', await conf.isEnabled());
  await conf.click(); await ctx.pause(3000);
  const t = await page.locator('main').innerText();
  console.log(t.slice(0,900).replace(/\n+/g,' | '));
  await ctx.check('returned shows reason', async()=>/title to the rule/i.test(t));
  await ctx.shot('returned');
});


