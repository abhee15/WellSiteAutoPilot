const { spawnSync } = require('child_process');
const steps = process.argv.slice(2).length ? process.argv.slice(2) : [
 '00-look','01-connections','02-test-connections','03-import-wells','04-views','04b-view-one-well','05-filters',
 '06-author','07b-scenarios','08-review','09-withdraw','10-discard-orphan','11-approve','12-assign',
 '13-validate-activate','15-run-shadow','16-runs-overview','17-runs-page','18-runs-filters',
 '19-author-depth','20-new-version','40-complex-logic-author','41-complex-scenarios','42-complex-approve-run',
 '50-recommend-author','51-recommend-run','52-recommend-overlap','53-recommend-scheduled','54-recommendations-page','55-recommendation-review','56-admin-pages'];
const rows = [];
for (const s of steps) {
  const r = spawnSync('node', [`steps/${s}.js`], { encoding: 'utf8', cwd: __dirname });
  const out = (r.stdout || '') + (r.stderr || '');
  const pass = (out.match(/^PASS /gm) || []).length, fail = (out.match(/^FAIL /gm) || []).length;
  rows.push({ s, pass, fail, crashed: r.status !== 0 });
  console.log(`${s.padEnd(34)} pass=${pass} fail=${fail}${r.status !== 0 ? ' CRASH' : ''}`);
}
const bad = rows.filter(r => r.fail || r.crashed);
console.log(`\n${rows.length} steps, ${bad.length} with failures or crashes`);
process.exit(bad.length ? 1 : 0);
