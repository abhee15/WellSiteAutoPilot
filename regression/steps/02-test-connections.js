const { run } = require('../lib/cdp');
run('02-test-connections', async (page, ctx) => {
  for (const n of ['MEINWESSWKS6','USDCFSTAPPTS010']) {
    await page.goto(ctx.base + '/#connections'); await page.waitForLoadState('networkidle'); await ctx.pause(1500);
    await page.getByText(n).first().click(); await ctx.pause(1000);
    await page.getByRole('button',{name:'Test connection'}).click(); await ctx.pause(6000);
    const body = await page.locator('main').innerText();
    await ctx.shot('test-'+n);
    console.log(n, body.split('\n').filter(l=>/test|success|fail|reach|token|error|healthy/i.test(l)).slice(0,8));
    ctx.check(n+'/healthy', /Healthy/.test(body) && !/fail/i.test(body.replace(/Check for changes/g,'')), '');
  }
});

