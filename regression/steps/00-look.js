const { run } = require('../lib/cdp');
// Walks every top-level page, records headings, buttons and layout overflow, and reports page errors.
run('00-look', async (page, ctx) => {
  await page.goto(ctx.base + '/');
  await page.waitForLoadState('networkidle');
  await ctx.pause(2000);
  const links = await page.getByRole('navigation').first().getByRole('link').evaluateAll((els) => els.map((e) => ({ t: e.textContent.trim(), h: e.getAttribute('href') })));
  console.log(JSON.stringify(links));
  for (const l of links) {
    if (!l.h || !l.h.startsWith('#')) continue;
    await page.goto(ctx.base + '/' + l.h);
    await page.waitForLoadState('networkidle');
    await ctx.pause(1200);
    const h = await page.getByRole('heading').allInnerTexts();
    const overflow = await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 1);
    ctx.check(`page ${l.t}`, h.length > 0 && !overflow, `headings=${h.slice(0, 4).join(' / ')}; hscroll=${overflow}`);
    await ctx.shot(l.t.replace(/\W+/g, '_'));
  }
});
