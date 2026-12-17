const { run } = require('./lib/cdp'); const { assign } = require('./lib/assign');
run('tmp', async (page, ctx) => {
  const r = await assign(page, ctx, { view:'RT view USDCFSTAPPTS010', module:'RT Recommend SPM · 1.0.0', name:'RT Autonomous gate - USDC', mode:'Autonomous', save:false });
  const t=await page.locator('main').innerText(); const i=t.indexOf('Run mode'); console.log(t.slice(i,i+1500).replace(/\n+/g,' | '));
  console.log('save enabled:', await page.getByRole('button',{name:'Save draft'}).isEnabled());
});
