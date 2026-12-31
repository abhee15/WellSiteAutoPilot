// Opens a configuration on Logic setup, expanding its module group first when the configuration is collapsed.
module.exports.openConfig = async (page, ctx, name, group = 'RT Speed watch') => {
  await ctx.go('#logic'); await ctx.pause(2000);
  const b = page.getByRole('button', { name });
  if (!(await b.count())) { await page.getByRole('button', { name: new RegExp('^' + group + '(?! -)') }).first().click(); await ctx.pause(800); }
  await b.first().click(); await ctx.pause(2000);
};
