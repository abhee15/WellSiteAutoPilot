const { run } = require('../lib/cdp');
const targets = [['CygNet view 27212', 'CygNet idle time review', 'CygNet idle - 27212'], ['CygNet view 9077', 'CygNet efficiency review', 'CygNet efficiency - 9077']];
run('c04-assign', async (page, ctx) => {
  for (const [view, module, cfg] of targets) {
    await ctx.go('#assets');
    await page.locator('select').first().selectOption({ label: await page.locator('option', { hasText: view }).first().innerText() }); await ctx.pause(1500);
    await page.getByRole('link', { name: 'Assign logic' }).click(); await ctx.pause(3000);
    const sel = page.getByLabel(/^Approved module version/);
    const opts = await sel.locator('option').allInnerTexts();
    const label = opts.find((o) => o.includes(module));
    ctx.check(cfg + '/module-offered', !!label, opts.join(' | '));
    if (!label) continue;
    await sel.selectOption({ label }); await ctx.pause(2500);
    await page.getByLabel(/^Configuration name/).fill(cfg); await ctx.pause(800);
    console.log((await page.locator('main').innerText()).replace(/\n+/g, ' | ').slice(0, 2500));
    await page.getByRole('button', { name: 'Save draft' }).click(); await ctx.pause(4000);
    const t = await page.locator('main').innerText();
    ctx.check(cfg + '/saved-draft', t.includes(cfg) && !/error|failed/i.test(t.slice(0, 400)), t.slice(0, 400).replace(/\n+/g, ' | '));
  }
});
