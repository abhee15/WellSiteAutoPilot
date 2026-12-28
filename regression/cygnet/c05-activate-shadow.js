const { run } = require('../lib/cdp');
const names = ['CygNet idle - 27212', 'CygNet efficiency - 9077'];
const text = async (page) => ((await page.locator('main').innerText()).split('Configuration details')[1] || '').replace(/\n+/g, ' | ');
async function open(page, ctx, name) {
  await ctx.go('#logic'); await ctx.pause(1500);
  const b = page.getByRole('button', { name });
  if (!(await b.count())) await page.getByRole('button', { name: /^CygNet (idle|efficiency) review/ }).first().click();
  await ctx.pause(800);
  await b.first().click(); await ctx.pause(2000);
}
run('c05-activate-shadow', async (page, ctx) => {
  for (const name of names) {
    await open(page, ctx, name);
    if (await page.getByRole('button', { name: /^Validate revision 1/ }).count() === 0 && (await page.getByText('Revisions', { exact: true }).count())) await page.getByText('Revisions', { exact: true }).first().click();
    await ctx.pause(800);
    if (await page.getByRole('button', { name: 'Validate revision 1' }).count()) {
      await page.getByRole('button', { name: 'Validate revision 1' }).click(); await ctx.pause(5000);
      ctx.check(name + '/validated', /Revision validated/.test(await text(page)), '');
    }
    if (await page.getByRole('button', { name: /Review activation/ }).count()) {
      await page.getByRole('button', { name: /Review activation/ }).click(); await ctx.pause(1000);
      await page.getByRole('button', { name: 'Activate reviewed revision' }).click(); await ctx.pause(4000);
    }
    await open(page, ctx, name);
    let t = await text(page);
    ctx.check(name + '/live', /is live in Shadow mode/.test(t), t.slice(0, 200));
    await page.getByRole('button', { name: /Run active revision/ }).click(); await ctx.pause(1000);
    await page.getByRole('button', { name: 'Review shadow run' }).click(); await ctx.pause(2000);
    await page.getByRole('button', { name: /Run reviewed shadow revision/ }).click(); await ctx.pause(20000);
    t = await text(page);
    console.log(name, 'after =>', t.slice(0, 2500));
    ctx.check(name + '/shadow-ran', /Succeeded|Completed|PUMP|IDLE|EFF_/i.test(t), '');
  }
});

