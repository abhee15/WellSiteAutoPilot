const { run } = require('../lib/cdp');
const plan = [
  ['MEINWESSWKS6', ['RPOC-00007','RPOC-00009']],
  ['USDCFSTAPPTS010', ['AEPOC2','AR-ESP4']],
];
run('03-import-wells', async (page, ctx) => {
  for (const [conn, wells] of plan) {
    await page.goto(ctx.base + '/#connections'); await page.waitForLoadState('networkidle'); await ctx.pause(1500);
    await page.getByText(conn).first().click(); await ctx.pause(1500);
    await page.getByRole('button',{name:'Discover'}).click();
    await page.getByText('Choose individual wells').waitFor({timeout:120000});
    await page.getByText('Choose individual wells').click(); await ctx.pause(500);
    for (const w of wells) {
      await page.getByLabel('Search what was found').fill(w);
      await page.getByRole('button',{name:'Apply filters'}).click(); await ctx.pause(2000);
      await page.getByRole('checkbox',{name:'Select '+w,exact:true}).check();
    }
    await page.getByRole('button',{name:'Review import'}).click(); await ctx.pause(2000);
    await ctx.shot('review-'+conn);
    const btn = page.getByRole('button',{name:/^Import \d+ wells?$/});
    ctx.check(conn+'/import-button', await btn.count()>0, '');
    await btn.first().click(); await ctx.pause(1000); await page.getByRole('button',{name:'Yes, import'}).click(); await ctx.pause(8000);
    const t = await page.locator('main').innerText();
    await ctx.shot('imported-'+conn);
    ctx.check(conn+'/import-result', /Imported|were imported|imported \\d|created/i.test(t) && !/Yes, import/.test(t), t.split('\n').filter(l=>/mport/.test(l)).slice(0,4).join(' | '));
  }
});


