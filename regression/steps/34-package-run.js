const { run } = require('../lib/cdp'); const { validateActivate, runOnce } = require('../lib/config');
run('34-package-run', async (page, ctx) => {
  const n='RT Package check - USDC';
  const v = await validateActivate(page, ctx, n);
  console.log('validated', v.validated, v.text.split('Configuration details')[1]?.slice(0,500).replace(/\n+/g,' | '));
  if (!v.validated) return;
  const t = await runOnce(page, ctx, n);
  console.log(t.split('Run details')[1]?.slice(0,1800).replace(/\n+/g,' | ') || t.slice(0,1500).replace(/\n+/g,' | '));
  await ctx.shot('pkg-run');
});
