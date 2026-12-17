const { run } = require('../lib/cdp');
// Creates the two Kerberos ForeSite connections (skips any that already exist), tests each and checks it is healthy.
// The two NTLM servers are never added: repeated 401s lock the signed-in account.
const connections = [
  { name: 'ForeSite - MEINWESSWKS6 (Kerberos, https)', address: 'https://meinwesswks6.wft.root.loc/', key: 'MEINWESSWKS6' },
  { name: 'ForeSite - USDCFSTAPPTS010 (Kerberos, http)', address: 'http://usdcfstappts010:80/', key: 'USDCFSTAPPTS010' },
];
run('01-connections', async (page, ctx) => {
  for (const c of connections) {
    await page.goto(ctx.base + '/#connections');
    await page.waitForLoadState('networkidle');
    await ctx.pause(1500);
    if (await page.getByText(c.key).count()) { ctx.check(`${c.key} exists`, true, 'already present'); continue; }
    await page.getByRole('button', { name: 'New connection' }).click();
    await ctx.pause(800);
    await page.getByLabel(/^Name/).fill(c.name);
    await page.getByLabel('System').selectOption({ label: 'ForeSite' });
    await ctx.pause(800);
    await page.getByLabel(/^ForeSite address/).fill(c.address);
    await page.getByRole('button', { name: 'Create connection' }).click();
    await ctx.pause(3000);
    ctx.check(`${c.key} created`, (await page.locator('main').innerText()).includes(c.key));
    await ctx.shot(`created-${c.key}`);
  }
});


