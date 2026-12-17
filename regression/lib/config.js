// Validate, activate and run one configuration on Logic setup. Never approves recommendations.
async function openConfig(page, ctx, name) {
  await ctx.go('#logic'); await ctx.pause(1800);
  const b = page.getByRole('button', { name }).first();
  if (!(await b.count())) {
    const expand = page.getByRole('button', { name: 'Expand all' });
    if (await expand.count()) { await expand.click(); await ctx.pause(600); }
  }
  await b.click(); await ctx.pause(2000);
}
async function validateActivate(page, ctx, name) {
  await openConfig(page, ctx, name);
  await page.getByText('Revisions', { exact: true }).first().click(); await ctx.pause(800);
  await page.getByRole('button', { name: /^Validate revision/ }).click(); await ctx.pause(4500);
  const validated = await page.getByRole('button', { name: /Review activation/ }).count();
  const vtext = await page.locator('main').innerText();
  if (!validated) return { validated: false, text: vtext };
  await page.getByRole('button', { name: /Review activation/ }).click(); await ctx.pause(1200);
  await page.getByRole('button', { name: 'Activate reviewed revision' }).click(); await ctx.pause(4000);
  return { validated: true, text: await page.locator('main').innerText() };
}
async function runOnce(page, ctx, name, wait = 15000) {
  await openConfig(page, ctx, name);
  await page.getByRole('button', { name: /Run active revision/ }).click(); await ctx.pause(800);
  await page.getByRole('button', { name: 'Review shadow run' }).click(); await ctx.pause(1500);
  await page.getByRole('button', { name: /Run reviewed shadow revision/ }).click(); await ctx.pause(wait);
  return (await page.locator('main').innerText());
}
module.exports = { openConfig, validateActivate, runOnce };

