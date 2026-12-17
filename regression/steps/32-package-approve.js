const { run } = require('../lib/cdp');
run('32-package-approve', async (page, ctx) => {
  await ctx.go('#logic'); await ctx.pause(2000);
  await page.getByRole('link',{name:/^Modules/}).click(); await ctx.pause(1500);
  await page.getByRole('button',{name:/Well Input Check/}).first().click(); await ctx.pause(1500);
  const done = await page.getByText(/Approve this version/).count();
  if (done) {
    await page.getByRole('button',{name:/Approve this version/}).click(); await ctx.pause(800);
    await page.getByLabel(/Reason \(recorded/).fill('Regression: offline-packaged module reviewed');
    await page.getByRole('button',{name:'Approve version'}).click(); await ctx.pause(4000);
  }
  for (let i=0;i<6;i++){
    const t=(await page.locator('main').innerText()).split('Module details')[1]||'';
    console.log(i, t.slice(0,900).replace(/\n+/g,' | '));
    if (/Delivered|delivered to/i.test(t) && !/has not been recorded/.test(t)) break;
    const c=page.getByRole('button',{name:'Check again'}); if(await c.count()) await c.click(); await ctx.pause(6000);
  }
  await ctx.shot('package-approved');
});
