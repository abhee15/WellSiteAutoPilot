const { run } = require('../lib/cdp');
run('20-new-version', async (page, ctx) => {
  await ctx.go('#authoring'); await ctx.pause(2000);
  await page.getByText('RT Speed watch').first().click(); await ctx.pause(2500);
  await page.getByRole('button',{name:'Create new version'}).click(); await ctx.pause(3500);
  let t = await page.locator('main').innerText();
  console.log(t.slice(0,500).replace(/\n+/g,' | '));
  await ctx.check('new version: no self name-taken message', async()=>!/already have a module called/i.test(t));
  await ctx.shot('newver');
  await page.getByRole('button',{name:/^Rules/}).click(); await ctx.pause(800);
  await page.locator('details').evaluateAll(ds=>ds.forEach(d=>{d.open=true;}));
  await page.getByLabel('Title').first().fill('Speed seen v2').catch(e=>console.log('no title'));
  await ctx.pause(500);
  const save = page.getByRole('button',{name:'Save',exact:true});
  console.log('save enabled', await save.isEnabled());
  await save.click(); await ctx.pause(2500);
  t = await page.locator('main').innerText(); console.log(t.slice(0,300).replace(/\n+/g,' | '));
  await ctx.shot('newver-saved');
});
