const { run } = require('../lib/cdp'); const { assign } = require('../lib/assign'); const { validateActivate } = require('../lib/config');
const CFG='RT Recommend scheduled - MEIN';
run('53-recommend-scheduled', async (page, ctx) => {
  await assign(page, ctx, { view:'RT view MEINWESSWKS6', module:'RT Recommend SPM · 1.0.0', name:CFG, mode:'Recommendation', save:false });
  await page.getByLabel('Run this logic').selectOption({label:'On a schedule'}); await ctx.pause(800);
  const d = new Date(Date.now()+90*1000); const p=n=>String(n).padStart(2,'0');
  await page.getByLabel(/^Start date/).fill(`${d.getFullYear()}-${p(d.getMonth()+1)}-${p(d.getDate())}`);
  await page.getByLabel(/^Start time/).fill(`${p(d.getHours())}:${p(d.getMinutes())}`);
  await page.getByLabel(/^Repeat interval/).fill('1');
  await page.getByLabel('Repeat unit').selectOption({label:'Hours'});
  await ctx.shot('schedule-form');
  const btn=page.getByRole('button',{name:'Save draft'});
  ctx.check('sched/save-enabled', await btn.isEnabled(), (await page.locator('main').innerText()).match(/[^\n]*(required|must|before)[^\n]*/g)?.join(' | ')||'');
  await btn.click(); await ctx.pause(4000);
  ctx.check('sched/saved', (await page.locator('main').innerText()).includes(CFG), '');
  const v = await validateActivate(page, ctx, CFG);
  const t = v.text; console.log(v.validated, t.match(/[^\n]*(overlap|OVERLAP|already|another)[^\n]*/g));
  await ctx.shot('overlap');
  ctx.check('sched/activated', v.validated && !/OVERLAP/.test(t), '');
});

