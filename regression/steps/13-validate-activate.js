const { run } = require('../lib/cdp');
run('13-validate-activate', async (page, ctx) => {
  for (const name of ['RT Speed watch - USDC','RT Speed watch - MEIN']) {
    await ctx.go('#logic'); await ctx.pause(1500);
    const b = page.getByRole('button',{name});
    if (!(await b.count())) await page.getByRole('button',{name:'RT Speed watch',exact:true}).click();
    await ctx.pause(800); await b.click(); await ctx.pause(2000);
    await page.getByText('Revisions',{exact:true}).first().click(); await ctx.pause(1000);
    await page.getByRole('button',{name:'Validate revision 1'}).click(); await ctx.pause(4000);
    const t = (await page.locator('main').innerText()).split('Configuration details')[1]||'';
    console.log(name, '=>', t.slice(0,900).replace(/\n+/g,' | '));
    console.log(await page.getByRole('button').allInnerTexts());
    await ctx.shot('validated-'+name.split(' ').pop());
  }
});

