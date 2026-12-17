const { run } = require('../lib/cdp');
// Creates the CygNet connections by domain number (skips any that already exist) and records what each test says.
const domains = [27212, 9033, 9077];
run('01b-cygnet-connections', async (page, ctx) => {
  for (const d of domains) {
    const name = `CygNet - domain ${d}`;
    await page.goto(ctx.base + '/#connections');
    await page.waitForLoadState('networkidle');
    await ctx.pause(1500);
    if (await page.getByText(name).count()) { ctx.check(`${name} exists`, true, 'already present'); continue; }
    await page.getByRole('button', { name: 'New connection' }).click();
    await ctx.pause(800);
    await page.getByLabel(/^Name/).fill(name);
    await page.getByLabel('System').selectOption({ label: 'CygNet' });
    await ctx.pause(800);
    await page.getByLabel(/^Domain/).fill(String(d));
    await page.getByRole('button', { name: 'Create connection' }).click();
    await ctx.pause(3000);
    ctx.check(`${name} created`, (await page.locator('main').innerText()).includes(name));
    await ctx.shot(`created-cygnet-${d}`);
  }
});
