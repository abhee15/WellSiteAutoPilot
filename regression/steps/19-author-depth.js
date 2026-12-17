const { run } = require('../lib/cdp');
run('19-author-depth', async (page, ctx) => {
  await ctx.go('#authoring'); await ctx.pause(2000);
  await page.getByText('New module',{exact:true}).first().click(); await ctx.pause(1500);
  // duplicate name on create
  await page.getByLabel('Name',{exact:true}).fill('RT Speed watch'); await ctx.pause(800);
  let t = await page.locator('main').innerText();
  const dup = t.match(/[^\n]*already[^\n]*/)?.[0];
  await ctx.check('create: duplicate module name warned', async()=>!!dup); console.log('dup msg:',dup);
  console.log('Create enabled with dup?', await page.getByRole('button',{name:'Create'}).isEnabled());
  await page.getByLabel('Name',{exact:true}).fill('RT Depth Check');
  await page.getByLabel('Provider').selectOption({label:'ForeSite'});
  await page.getByRole('button',{name:'Create'}).click(); await ctx.pause(3500);
  await page.getByLabel('Source').selectOption({label:'Current values'}); await ctx.pause(1000);
  await page.getByLabel('Reading').selectOption({label:'CurrentSPM (SPM)'}); await ctx.pause(800);
  await page.getByLabel(/Maximum age/).fill('86400');
  await page.getByRole('button',{name:/^Rules/}).click(); await ctx.pause(800);
  const nm = page.getByLabel('Name',{exact:true}).last();
  await page.getByLabel('Start from').selectOption({label:'Blank rule'});
  await nm.fill('Alpha'); await page.getByRole('button',{name:'Add rule'}).click(); await ctx.pause(1200);
  await nm.fill('Alpha'); await ctx.pause(600);
  console.log('dup rule msg:', (await page.locator('main').innerText()).match(/[^\n]*(already|same name|unique)[^\n]*/i)?.[0]);
  console.log('Add rule enabled on dup?', await page.getByRole('button',{name:'Add rule'}).isEnabled());
  await ctx.shot('dup-rule');
  // rule without When
  await page.locator('details').evaluateAll(ds=>ds.forEach(d=>{d.open=true;}));
  const save = page.getByRole('button',{name:'Save',exact:true});
  console.log('Save enabled (empty When)?', await save.isEnabled());
  console.log((await page.locator('main').innerText()).match(/To save[^\n]*/)?.[0]);
  await ctx.shot('empty-when');
  // fill and save
  await page.getByLabel('When').last().fill('CurrentSPM >= 0');
  await page.getByLabel('Outcome',{exact:true}).last().selectOption({label:'Report only'});
  await page.getByLabel(/^Reason\*?$/).last().fill('SPM {CurrentSPM}');
  await page.getByLabel(/^Outcome code/).last().fill('ALPHA'); await ctx.pause(500);
  await save.click(); await ctx.pause(2500);
  await page.getByRole('button',{name:'Submit for review'}).click(); await ctx.pause(3000);
  console.log((await page.locator('main').innerText()).slice(0,600).replace(/\n+/g,' | '));
  await ctx.shot('submitted');
});
