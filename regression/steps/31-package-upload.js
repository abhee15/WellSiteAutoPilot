const { run } = require('../lib/cdp');
run('31-package-upload', async (page, ctx) => {
  await ctx.go('#logic'); await ctx.pause(2500);
  await page.getByRole('link',{name:/^Modules/}).click(); await ctx.pause(2000);
  const sum = page.getByText(/Upload.*package|Add.*package/i).first();
  console.log('summary found', await sum.count());
  if (await sum.count()) await sum.click();
  await ctx.pause(600);
  console.log(await page.locator('input[type=file]').count());
  const up = async (file) => {
    await page.locator('input[type=file]').setInputFiles(file);
    await page.getByRole('button',{name:/^Upload/}).last().click(); await ctx.pause(3500);
    const t = await page.locator('main').innerText();
    return (t.match(/[^\n]*(Saved|saved|rejected|cannot|could not|already|new version|denied)[^\n]*/g)||[]).slice(0,3).join(' || ');
  };
  const P='D:\\AppData\\Temp\\wsa-pkg\\';
  let r = await up(P+'good.wsamodule'); console.log('good ->', r);
  await ctx.check('package uploaded', async()=>/rt1217/.test(r)||/uploaded|saved/i.test(r));
  r = await up(P+'good.wsamodule'); console.log('re-upload same ->', r);
  r = await up(P+'changed.wsamodule'); console.log('same version changed bytes ->', r);
  await ctx.check('changed bytes for same version rejected', async()=>/new version|rejected|cannot/i.test(r));
  r = await up(P+'garbage.wsamodule'); console.log('garbage ->', r);
  await ctx.check('garbage rejected', async()=>/rejected|cannot|could not/i.test(r));
  await ctx.shot('upload');
  console.log((await page.locator('main').innerText()).slice(0,1500).replace(/\n+/g,' | '));
});
