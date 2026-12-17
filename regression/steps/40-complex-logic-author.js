const { run } = require('../lib/cdp');
const NAME='RT Complex logic';
run('40-complex-logic-author', async (page, ctx) => {
  await ctx.go('#authoring'); await ctx.pause(2000);
  const ex = page.getByText(NAME).first();
  if (await ex.count()) { await ex.click(); await ctx.pause(2500); }
  else {
    await page.getByText('New module',{exact:true}).first().click(); await ctx.pause(1000);
    await page.getByLabel('Name',{exact:true}).fill(NAME);
    await page.getByLabel('Provider').selectOption({label:'ForeSite'});
    await page.getByRole('button',{name:'Create'}).click(); await ctx.pause(3500);
  }
  const tab = async n=>{ await page.getByRole('button',{name:new RegExp('^'+n)}).click(); await ctx.pause(600); };
  const open = async()=>page.locator('details').evaluateAll(ds=>ds.forEach(d=>{d.open=true;}));
  const add = async (n,btn)=>{ await page.getByLabel('Name',{exact:true}).last().fill(n); await page.getByRole('button',{name:btn}).click(); await ctx.pause(900); await open(); };
  // input
  await page.getByLabel('Source').selectOption({label:'Current values'}); await ctx.pause(1000);
  await page.getByLabel('Reading').selectOption({label:'CurrentSPM (SPM)'});
  await page.getByLabel(/Maximum age/).fill('86400'); await ctx.pause(500);
  // setting
  await tab('Settings'); await add('MaxSpm','Add setting');
  await page.getByLabel('Default',{exact:true}).last().fill('20'); await page.getByLabel('Unit',{exact:true}).last().fill('SPM');
  await page.getByLabel('Can be changed when assigned').last().check().catch(()=>{});
  // calculation
  await tab('Calculations'); await add('DoubleSpm','Add calculation');
  await page.getByLabel('Expression').last().fill('CurrentSPM * 2'); await page.getByLabel('Unit',{exact:true}).last().fill('SPM');
  // state
  await tab('Run state and alarms'); await add('LastSpm','Add state');
  await page.getByLabel('Alarms to clear on every run, separated by commas').fill('HIGH_SPM');
  // rules
  await tab('Rules');
  const rule = async (name,when,outcome,reason,code,alarm)=>{
    await page.getByLabel('Name',{exact:true}).last().fill(name);
    await page.getByLabel('Start from').selectOption({label:'Blank rule'});
    await page.getByRole('button',{name:'Add rule'}).click(); await ctx.pause(1200); await open();
    await page.getByLabel(/^When\s*\*?$/).last().fill(when);
    await page.getByLabel(/^Set LastSpm/).last().fill('CurrentSPM');
    await page.getByLabel('Outcome',{exact:true}).last().selectOption({label:outcome}); await ctx.pause(500);
    await page.getByLabel(/^Reason\*?$/).last().fill(reason);
    await page.getByLabel(/^Outcome code/).last().fill(code);
    if (alarm) await page.getByLabel('Alarm',{exact:true}).last().selectOption({label:alarm}); if (alarm) { await ctx.pause(400); await page.getByLabel(/^Alarm id/).last().fill('HIGH_SPM'); }
  };
  await rule('Hold','CurrentSPM < 0','Stop here and hold','Bad reading {CurrentSPM}','SPM_NEGATIVE');
  await rule('High','DoubleSpm > MaxSpm','Report only','Double speed {DoubleSpm} exceeds {MaxSpm}','HIGH_SPM','Set an alarm');
  await rule('Normal','CurrentSPM >= 0','Report only','Within limit at {CurrentSPM}','SPM_OK');
  await ctx.shot('complex-rules');
  const save = page.getByRole('button',{name:'Save',exact:true});
  ctx.check('complex/save-enabled', await save.isEnabled(), (await page.locator('main').innerText()).match(/To save[^\n]*/)?.[0]||'');
  await save.click(); await ctx.pause(3000);
  const t = await page.locator('main').innerText();
  ctx.check('complex/saved', /Saved|saved/.test(t), t.match(/[^\n]*[Ss]aved[^\n]*/)?.[0]||'');
  const counts = await page.getByRole('button',{name:/^(Inputs|Settings|Calculations|Rules|Run state)/}).allInnerTexts();
  console.log(counts.join(' | ').replace(/\n/g,' '));
  await ctx.shot('complex-saved');
});



