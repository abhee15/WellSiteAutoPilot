const { run } = require('../lib/cdp');
const targets = [['RT view USDC rod pump','RT Speed watch - USDC'],['RT view MEINWESSWKS6','RT Speed watch - MEIN']];
run('12-assign', async (page, ctx) => {
  for (const [view, cfg] of targets) {
    await ctx.go('#assets');
    await page.locator('select').first().selectOption({label: await page.locator('option',{hasText:view}).first().innerText()}); await ctx.pause(1500);
    await page.getByRole('link',{name:'Assign logic'}).click(); await ctx.pause(3000);
    await page.getByLabel(/^Approved module version/).selectOption({label:'RT Speed watch · 1.0.0'}); await ctx.pause(2000);
    await page.getByLabel(/^Configuration name/).fill(cfg); await ctx.pause(800);
    await ctx.shot('assign-'+view.replace(/\W/g,''));
    console.log((await page.locator('main').innerText()).split('Choose the logic')[1]?.slice(0,1500).replace(/\n+/g,' | '));
    await page.getByRole('button',{name:'Save draft'}).click(); await ctx.pause(4000);
    const t = await page.locator('main').innerText();
    ctx.check(cfg+'/saved-draft', t.includes(cfg) && !/error|failed/i.test(t.slice(0,400)), t.slice(0,300).replace(/\n+/g,' | '));
  }
});



