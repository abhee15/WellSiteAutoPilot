const { run } = require('../lib/cdp');
const NAME='RT Recommend SPM';
run('50-recommend-author', async (page, ctx) => {
  await ctx.go('#authoring'); await ctx.pause(2000);
  const ex = page.getByText(NAME).first();
  if (await ex.count()) { await ex.click(); await ctx.pause(2500); }
  else {
    await page.getByText('New module',{exact:true}).first().click(); await ctx.pause(1000);
    await page.getByLabel('Name',{exact:true}).fill(NAME);
    await page.getByLabel('Provider').selectOption({label:'ForeSite'});
    await page.getByRole('button',{name:'Create'}).click(); await ctx.pause(3500);
  }
  await page.getByText('Workflow',{exact:true}).first().click(); await ctx.pause(600);
  await page.getByRole('button',{name:/^Inputs/}).click(); await ctx.pause(600);
  if (!(await page.getByLabel(/Maximum age/).count())) {
  await page.getByLabel('Source').selectOption({label:'Current values'}); await ctx.pause(1000);
  await page.getByLabel('Reading').selectOption({label:'CurrentSPM (SPM)'}); }
  await page.getByLabel(/Maximum age/).fill('86400'); await ctx.pause(400);
  await page.getByRole('button',{name:/^Rules/}).click(); await ctx.pause(800);
  if (!(await page.getByText('SlowDown',{exact:true}).count())) {
  await page.getByLabel('Name',{exact:true}).last().fill('SlowDown');
  await page.getByLabel('Start from').selectOption({label:'Change a setpoint when a value crosses a limit'});
  await page.getByRole('button',{name:'Add rule'}).click(); await ctx.pause(1500); }
  await page.locator('details').evaluateAll(ds=>ds.forEach(d=>{d.open=true;}));
  const L=(l,v)=>page.getByLabel(l,{exact:true}).last().fill(v);
  await page.getByLabel(/^When\s*\*?$/).last().fill('CurrentSPM > 8');
  await page.getByLabel('Command to send').selectOption({label:'Set VFDMaxSPM'}); await ctx.pause(500);
  if (await page.getByLabel('Unit',{exact:true}).last().isEnabled()) await L('Unit','SPM'); await L('Suggested value','CurrentSPM - 1');
  await page.getByLabel('Current value',{exact:true}).selectOption({label:'CurrentSPM'});
  await L('Lowest allowed','1'); await L('Highest allowed','30'); await L('Largest change','5');
  await page.getByLabel(/^Reason\*?$/).last().fill('Reduce max speed to {CurrentSPM} minus one');
  await ctx.shot('rec-rule');
  const save = page.getByRole('button',{name:'Save',exact:true});
  ctx.check('rec/save-enabled', await save.isEnabled(), (await page.locator('main').innerText()).match(/To save[^\n]*/)?.[0]||'');
  const bl=(await page.locator('main').innerText()).split('\n').filter(l=>/must|Enter|Needs|fix/i.test(l)); console.log(bl.join(' | '));
  if (await save.isEnabled()) { await save.click(); await ctx.pause(3000); }
  // scenario
  console.log((await page.locator('main label').allInnerTexts()).filter(x=>x));
  await page.getByLabel('CurrentSPM (SPM)',{exact:true}).fill('10');
  await page.getByRole('button',{name:'Run',exact:true}).click(); await ctx.pause(2500);
  const t = await page.locator('main').innerText(); const i = t.indexOf('Result'); const r=t.slice(i,i+700).replace(/\n+/g,' | ');
  console.log(r);
  ctx.check('rec/scenario-suggests-9', /9/.test(r)&&/CHANGE_SETPOINT/.test(r), r.slice(0,200));
  await ctx.shot('rec-scenario');
  const keep = page.getByRole('button',{name:'Keep as scenario'}); if (await keep.count()) { await keep.click(); await ctx.pause(800); }
  await page.getByLabel('CurrentSPM (SPM)',{exact:true}).fill('30');
  await page.getByRole('button',{name:'Run',exact:true}).click(); await ctx.pause(2500);
  const t2 = await page.locator('main').innerText(); const i2=t2.indexOf('Result'); console.log('SPM30:', t2.slice(i2,i2+500).replace(/\n+/g,' | '));
  await page.getByRole('button',{name:'Save',exact:true}).click(); await ctx.pause(2500);
});

