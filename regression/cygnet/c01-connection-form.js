const { run } = require('../lib/cdp');
// CygNet connection form: domain suggestions, validation, optional settings, and the test result a person reads.
// Read-only: creates no new connection unless the validation cases pass a bad value (they never save).
run('c01-connection-form', async (page, ctx) => {
  await ctx.go('#connections');
  await page.getByRole('button', { name: 'New connection' }).click(); await ctx.pause(800);
  await page.getByLabel('System').selectOption({ label: 'CygNet' }); await ctx.pause(800);

  const labels = ['Domain', 'Site and service', 'Facility filter', 'Point mapping'];
  for (const l of labels) {
    ctx.check(`form/has-field ${l}`, (await page.getByLabel(new RegExp('^' + l)).count()) > 0, '');
  }
  ctx.check('form/no-url-field', (await page.getByLabel(/address/i).count()) === 0, 'CygNet takes a domain, not an address');

  // Domain suggestions come from the host's CygNet client configuration.
  const domain = page.getByLabel(/^Domain/);
  await domain.click(); await ctx.pause(800);
  const listId = await domain.getAttribute('list');
  let options = [];
  if (listId) options = await page.locator(`datalist#${listId} option`).evaluateAll((els) => els.map((e) => e.getAttribute('value') + ' ' + (e.getAttribute('label') || e.textContent)));
  else options = await page.getByRole('option').allInnerTexts();
  ctx.check('suggestions/offered', options.length > 0, options.slice(0, 8).join(' | '));
  ctx.check('suggestions/include-27212', options.some((o) => o.includes('27212')), '');
  ctx.check('suggestions/never-show-ars-address', !/ars|\d+\.\d+\.\d+\.\d+/i.test(options.join(' ')), '');

  // Validation: nothing is saved by these cases.
  await page.getByLabel(/^Name/).fill('CygNet validation probe');
  for (const [bad, why] of [['', 'empty domain'], ['abc', 'non-numeric domain']]) {
    await domain.fill(bad); await ctx.pause(300);
    const typed = await domain.inputValue();
    await page.getByRole('button', { name: 'Create connection' }).click(); await ctx.pause(1200);
    const body = await page.locator('main').innerText();
    const stillOpen = (await page.getByRole('button', { name: 'Create connection' }).count()) > 0;
    const err = body.split('\n').filter((l) => /domain|required|whole|number|digits|invalid/i.test(l)).slice(0, 3).join(' | ');
    ctx.check(`validation/${why} is refused`, stillOpen, `typed="${typed}" ${err}`);
  }
  // The field holds five digits: a sixth is dropped silently, so a 6-digit paste becomes a different, valid domain.
  await domain.fill('123456');
  ctx.check('domain/field keeps at most 5 digits', (await domain.inputValue()).length <= 5, 'typed 123456, kept ' + (await domain.inputValue()));
  await domain.fill('');
  await ctx.shot('form-validation');

  // Optional fields are accepted and kept (facility filter and a point mapping with a clear syntax).
  await domain.fill('27212');
  await page.getByLabel(/^Site and service/).fill('NOT A SITE SERVICE'); await ctx.pause(300);
  await page.getByRole('button', { name: 'Create connection' }).click(); await ctx.pause(1500);
  ctx.check('validation/bad SITE.SERVICE is refused', (await page.getByRole('button', { name: 'Create connection' }).count()) > 0,
    (await page.locator('main').innerText()).split('\n').filter((l) => /site|service/i.test(l)).slice(0, 3).join(' | '));
  await ctx.shot('form-bad-siteservice');
  // A probe that was saved is removed so the step leaves no data behind.
  require('child_process').execFileSync('pwsh', ['-NoProfile', '-Command',
    '. D:\\WellSiteAutoPilot\\lm-ports\\spm-build\\api.ps1; Call GET connections | % { $_ } | ? { $_.name -eq "CygNet validation probe" } | % { Call DELETE ("connections/" + $_.id) | Out-Null }']);
  await page.reload(); await page.waitForLoadState('networkidle');
});
