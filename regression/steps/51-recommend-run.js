const { run } = require('../lib/cdp'); const { assign } = require('../lib/assign'); const { validateActivate, runOnce } = require('../lib/config');
const NAME='RT Recommend SPM', CFG='RT Recommend SPM - USDC';
run('51-recommend-run', async (page, ctx) => {
  const r = await assign(page, ctx, { view:'RT view USDC rod pump', module:NAME+' · 1.0.0', name:CFG, mode:'Recommendation' });
  console.log((r.before||'').match(/[^\n]*(Autonomous|command|Recommendation)[^\n]*/g));
  await ctx.check('rec/assign', async()=>r.after.includes(CFG));
  const v = await validateActivate(page, ctx, CFG);
  await ctx.check('rec/activated', async()=>v.validated);
  await ctx.go('#logic'); await ctx.pause(1500);
  await page.getByRole('button',{name:CFG}).first().click().catch(async()=>{await page.getByRole('button',{name:'Expand all'}).click(); await page.getByRole('button',{name:CFG}).first().click();}); await ctx.pause(2000);
  await page.getByText('Revisions',{exact:true}).first().click(); await ctx.pause(800);
  console.log(await page.getByRole('button').allInnerTexts());  await ctx.shot('run');
});


