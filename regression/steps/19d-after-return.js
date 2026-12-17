const { run } = require('../lib/cdp');
run('19d-after-return', async (page, ctx) => {
  await ctx.go('#authoring'); await ctx.pause(2000);
  console.log((await page.locator('main').innerText()).slice(0,700).replace(/\n+/g,' | '));
  await page.getByText('RT Depth Check').first().click(); await ctx.pause(2500);
  const t = await page.locator('main').innerText();
  console.log(t.slice(0,700).replace(/\n+/g,' | '));
  await ctx.check('author sees returned reason', async()=>/title to the rule/i.test(t));
  await ctx.shot('author-after-return');
});
