const { run } = require('../lib/cdp'); const { assign } = require('../lib/assign'); const { validateActivate, runOnce } = require('../lib/config');
const NAME='RT Complex logic', CFG='RT Complex logic - USDC';
run('42-complex-approve-run', async (page, ctx) => {
  await ctx.go('#authoring'); await ctx.pause(2000);
  const r = await assign(page, ctx, { view:'RT view USDC rod pump', module:NAME+' · 1.0.0', name:CFG });
  await ctx.check('complex/assign', async()=>r.after.includes(CFG));
  const v = await validateActivate(page, ctx, CFG);
  await ctx.check('complex/activated', async()=>v.validated);
  const out = await runOnce(page, ctx, CFG, 20000);
  const d = out.split('Run details')[1]||''; console.log(d.slice(0,1800).replace(/\n+/g,' | '));
  await ctx.check('complex/run-completed', async()=>/Completed/.test(d.slice(0,120)));
  await ctx.check('complex/run-outcome', async()=>/SPM_OK|HIGH_SPM/.test(d));
  await ctx.shot('run');
});

