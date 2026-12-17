const { run } = require('../lib/cdp');
run('15-run-shadow', async (page, ctx) => {
  for (const name of ['RT Speed watch - MEIN','RT Speed watch - USDC']) {
    await ctx.go('#logic'); await ctx.pause(1500);
    await page.getByRole('button',{name}).click(); await ctx.pause(2000);
    await page.getByRole('button',{name:/Run active revision/}).click(); await ctx.pause(1000);
    await page.getByRole('button',{name:'Review shadow run'}).click(); await ctx.pause(2000);
    console.log(name,'=>',(await page.locator('main').innerText()).split('Shadow execution')[1]?.slice(0,900).replace(/\n+/g,' | '));
    console.log(await page.getByRole('button').allInnerTexts().then(a=>a.slice(-5)));
    await page.getByRole('button',{name:/Run reviewed shadow revision/}).click(); await ctx.pause(15000);
    console.log(name,'after =>',(await page.locator('main').innerText()).split('Configuration details')[1]?.slice(0,1800).replace(/\n+/g,' | '));
    await ctx.shot('ran-'+name.split(' ').pop());
  }
});
