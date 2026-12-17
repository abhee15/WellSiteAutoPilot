const { run } = require('../lib/cdp');
run('19b-return-for-changes', async (page, ctx) => {
  await page.getByRole('button',{name:/^Tests/}).click(); await ctx.pause(1000);
  await page.getByLabel('CurrentSPM (SPM)',{exact:true}).fill('5');
  await page.getByRole('button',{name:'Run',exact:true}).click(); await ctx.pause(2500);
  await page.getByRole('button',{name:'Keep as scenario'}).click(); await ctx.pause(800);
  await page.getByRole('button',{name:'Save',exact:true}).click(); await ctx.pause(2500);
  await page.getByRole('button',{name:'Submit for review'}).click(); await ctx.pause(3000);
  console.log((await page.locator('main').innerText()).slice(0,500).replace(/\n+/g,' | '));
  await page.getByRole('button',{name:'Open for review'}).click().catch(e=>console.log('no open btn')); await ctx.pause(2500);
  await page.getByRole('button',{name:'Request changes'}).click(); await ctx.pause(800);
  const f = page.getByLabel(/Changes needed/);
  const conf = page.getByRole('button',{name:/Request changes|Return/}).last();
  console.log('confirm enabled with empty reason?', await conf.isEnabled());
  await f.fill('Please add a title to the rule.'); await ctx.pause(400);
  await conf.click(); await ctx.pause(3000);
  const t = await page.locator('main').innerText();
  console.log(t.slice(0,900).replace(/\n+/g,' | '));
  await ctx.check('returned for changes shown', async()=>/changes/i.test(t) && /title to the rule/i.test(t));
  await ctx.shot('returned');
});

