const { run } = require('../lib/cdp');
const NAME = process.env.MODULE || 'RT Speed watch';
module.exports.open = async (page, ctx) => {
  await page.goto(ctx.base + '/#authoring'); await page.waitForLoadState('networkidle'); await ctx.pause(2500);
  const lv=page.getByRole('button',{name:'Leave without saving'}); if(await lv.count()){ await lv.click(); await ctx.pause(1500); }
  await page.getByText(NAME).first().click(); await ctx.pause(2500);
};
if (require.main === module) run('07-tests-panel', async (page, ctx) => {
  await module.exports.open(page, ctx);
  await page.getByRole('button',{name:/^Tests/}).click(); await ctx.pause(1200);
  await ctx.shot('tests-panel');
  console.log((await page.locator('label').allInnerTexts()).filter(x=>x));
  console.log(await page.getByRole('button').allInnerTexts());
});
