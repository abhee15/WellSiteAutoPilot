const { run } = require('../lib/cdp');
const views = [['CygNet view 27212', 'CygNet - domain 27212', 3], ['CygNet view 9077', 'CygNet - domain 9077', 2]];
run('c03-views', async (page, ctx) => {
  for (const [name, conn, count] of views) {
    await ctx.go('#assets');
    if (await page.locator('option', { hasText: name }).count()) { ctx.check(name + '/already-exists-skip', true); continue; }
    await page.getByRole('button', { name: 'Create view' }).click(); await ctx.pause(800);
    await page.getByLabel(/^View name/).fill(name);
    await page.locator('select').filter({ has: page.locator('option', { hasText: conn }) }).first()
      .selectOption({ label: await page.locator('option', { hasText: conn }).first().innerText() });
    await ctx.pause(2000);
    await page.getByRole('button', { name: /Select all .* in this connection/ }).click(); await ctx.pause(800);
    const sel = await page.getByText(/Selected \w+ \(\d+\)/).first().innerText();
    ctx.check(name + '/selected-count', sel.includes('(' + count + ')'), sel);
    await page.getByRole('button', { name: 'Save view' }).click(); await ctx.pause(2500);
    await page.reload(); await page.waitForLoadState('networkidle'); await ctx.pause(2500);
    const opts = await page.locator('select').filter({ has: page.locator('option', { hasText: 'Default hierarchy' }) }).first().locator('option').allInnerTexts();
    ctx.check(name + '/persisted-after-reload', opts.some((o) => o.includes(name)), opts.join(' | '));
  }
});
