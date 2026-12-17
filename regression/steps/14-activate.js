const { run } = require('../lib/cdp');
run('14-activate', async (page, ctx) => {
  for (const name of ['RT Speed watch - USDC','RT Speed watch - MEIN']) {
    await ctx.go('#logic'); await ctx.pause(1500);
    const b = page.getByRole('button',{name});
    if (!(await b.count())) await page.getByRole('button',{name:'RT Speed watch',exact:true}).click();
    await ctx.pause(800); await b.click(); await ctx.pause(2000);
    await page.getByText('Revisions',{exact:true}).first().click(); await ctx.pause(1000);
    await page.getByRole('button',{name:/Review activation/}).click(); await ctx.pause(1000);
    await page.getByRole('button',{name:'Activate reviewed revision'}).click(); await ctx.pause(4000);
    await page.getByText('Overview',{exact:true}).first().click(); await ctx.pause(1500);
    console.log(name,'=>',(await page.locator('main').innerText()).split('Configuration details')[1]?.slice(0,1200).replace(/\n+/g,' | '));
    console.log(await page.getByRole('button').allInnerTexts());
    await ctx.shot('activated-'+name.split(' ').pop());
  }
});
