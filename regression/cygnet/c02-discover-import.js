const { run } = require('../lib/cdp');
// Discover each CygNet domain and import a few facilities as assets, through the UI.
// Read-only against CygNet. Idempotent: facilities already imported are reported, not re-imported.
const plan = [
  ['CygNet - domain 27212', ['8800_0001', '8800_0002', '8800_0003'], 'CYG_DEMO.UIS'],
  ['CygNet - domain 9077', ['8800_00001', '8800_00002']],
  ['CygNet - domain 9033', ['8800_00001', '8800_00002']],
];
run('c02-discover-import', async (page, ctx) => {
  for (const [conn, wells, scope] of plan) {
    await ctx.go('#connections');
    await page.getByText(conn, { exact: true }).first().click(); await ctx.pause(1500);
    if (scope) {
      // Domain 27212 has two services this account cannot read; discovery then withholds the whole list (gap), so scope to the readable one.
      const field = page.getByLabel(/^Site and service/);
      if ((await field.inputValue()) !== scope) {
        await field.fill(scope);
        await page.getByRole('button', { name: 'Save', exact: true }).click(); await ctx.pause(2500);
      }
      ctx.check(`${conn}/scoped to ${scope}`, (await page.getByLabel(/^Site and service/).inputValue()) === scope, '');
    }
    const started = Date.now();
    await page.getByRole('button', { name: 'Discover' }).click();
    await page.getByText(/Choose individual (wells|facilities)/).waitFor({ timeout: 120000 });
    const secs = ((Date.now() - started) / 1000).toFixed(1);
    const found = await page.locator('main').innerText();
    ctx.check(`${conn}/discovery-finished`, true, `${secs}s; ${found.split('\n').filter((l) => /found|facilit|well|more than|first|limit|complete/i.test(l)).slice(0, 4).join(' | ')}`);
    await page.getByText(/Choose individual (wells|facilities)/).click(); await ctx.pause(500);
    for (const w of wells) {
      await page.getByLabel('Search what was found').fill(w);
      await page.getByRole('button', { name: 'Apply filters' }).click(); await ctx.pause(2000);
      const box = page.getByRole('checkbox', { name: 'Select ' + w, exact: true });
      ctx.check(`${conn}/${w}-listed`, (await box.count()) === 1, '');
      if (await box.count()) await box.check();
    }
    await page.getByRole('button', { name: 'Review import' }).click(); await ctx.pause(2000);
    const btn = page.getByRole('button', { name: /^Import \d+ (wells?|facilit(y|ies))$/ });
    if (!(await btn.count())) { ctx.check(`${conn}/import-button`, false, (await page.locator('main').innerText()).slice(0, 300)); continue; }
    await btn.first().click(); await ctx.pause(1000);
    await page.getByRole('button', { name: 'Yes, import' }).click(); await ctx.pause(8000);
    const t = await page.locator('main').innerText();
    const lines = t.split('\n').filter((x) => /imported|created|already/i.test(x)).slice(0, 4).join(' | ');
    ctx.check(conn + '/import-result', /imported|created|already/i.test(t) && !/Step 2 of 2/.test(t), lines || t.slice(0, 200));
  }
});
