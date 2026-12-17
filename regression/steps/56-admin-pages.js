const { run } = require('../lib/cdp');
run('56-admin-pages', async (page, ctx) => {
  for (const [h,must] of [['#status',/Status/],['#access',/Access|roles/i],['#connections',/Connections|ForeSite/],['#overview',/Overview/],['#assets',/Assets/],['#recommendations',/Recommendations/],['#operations',/Runs/],['#logic',/Logic setup/],['#authoring',/Module authoring/]]) {
    await ctx.go(h); await ctx.pause(2000);
    const t = await page.locator('main').innerText();
    ctx.check('page '+h+' renders', must.test(t) && !/Something went wrong|Unhandled|undefined|\[object/i.test(t), t.slice(0,80).replace(/\n/g,' '));
    await ctx.shot('page'+h.slice(1));
  }
  await ctx.go('#status'); await ctx.pause(2000); console.log((await page.locator('main').innerText()).slice(0,1500).replace(/\n+/g,' | '));
});
