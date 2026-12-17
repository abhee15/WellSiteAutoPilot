// Assign an approved module version to a saved view from Assets & views.
// Returns the visible text so callers can assert on blockers, warnings and the saved draft.
async function assign(page, ctx, { view, module, name, mode, save = true }) {
  await ctx.go('#assets');
  const full = await page.locator('option', { hasText: view }).first().innerText();
  await page.locator('select').first().selectOption({ label: full }); await ctx.pause(1500);
  await page.getByRole('link', { name: 'Assign logic' }).click(); await ctx.pause(3000);
  await page.getByLabel(/^Approved module version/).selectOption({ label: module }); await ctx.pause(2500);
  await page.getByLabel(/^Configuration name/).fill(name); await ctx.pause(600);
  if (mode) { await page.getByLabel('Run mode').selectOption({ label: (await page.getByLabel('Run mode').locator('option').allInnerTexts()).find(o => o.startsWith(mode)) || mode }); await ctx.pause(1200); }
  const before = await page.locator('main').innerText();
  let after = before;
  const btn = page.getByRole('button', { name: 'Save draft' });
  if (save && await btn.isEnabled()) { await btn.click(); await ctx.pause(4000); after = await page.locator('main').innerText(); }
  return { before, after, canSave: await btn.isEnabled().catch(() => false) };
}
module.exports = { assign };

