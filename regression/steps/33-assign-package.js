const { run } = require('../lib/cdp'); const { assign } = require('../lib/assign');
run('33-assign-package', async (page, ctx) => {
  const r = await assign(page, ctx, { view:'RT view USDC rod pump', module:'ForeSite Well Input Check (dotnet) · 1.0.2-rt1217', name:'RT Package check - USDC' });
  console.log('canSave', r.canSave); console.log(r.before.split('Choose the logic')[1]?.slice(0,1800).replace(/\n+/g,' | '));
  await ctx.shot('assign-package');
});
