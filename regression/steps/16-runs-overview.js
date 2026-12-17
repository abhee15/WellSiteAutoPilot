const { run } = require('../lib/cdp');
run('16-runs-overview', async (page, ctx) => {
  for (const h of ['#runs','#overview','#recommendations','#status','#access']) {
    await ctx.go(h); await ctx.pause(2500);
    console.log('=====',h); console.log((await page.locator('main').innerText()).slice(0,1800).replace(/\n+/g,' | '));
    await ctx.shot(h.slice(1));
  }
});
