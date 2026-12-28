// Run with node tests/verify-lan-080.cjs [paired telemetry CSV].
// The instrumented Anchor Bay Landing trial emits unquoted, comma-free fields.
const assert = require('node:assert/strict')
const [header,...lines] = require('node:fs').readFileSync(
  process.argv[2] || 'Graphical-LAN-080.csv','utf8').trim().split(/\r?\n/)
const keys = header.split(',')
const rows = lines.map(line => {
  const values = line.split(',')
  assert.equal(values.length, keys.length)
  return Object.fromEntries(keys.map((k,i)=>[k,values[i]]))
})
const last = rows.at(-1)
assert.ok(rows.length > 4000 && +rows[0].elapsed_s < 1 && +last.elapsed_s >= 599, 'Ten minutes of observations required')
for (let i=1; i<rows.length; i++) {
  assert.ok(+rows[i].elapsed_s > +rows[i-1].elapsed_s, 'Non-monotonic sample time')
  assert.ok(+rows[i].sequence >= +rows[i-1].sequence, 'Sequence went backwards')
}
for (const side of ['client','server']) {
  function expectSequence(field, expected) {
    const k = side+'_'+field
    const actual = rows.map(r=>r[k]).filter((v,i,a)=>i===0 || v!==a[i-1])
    assert.deepEqual(actual,expected,k)
  }
  expectSequence('plans',['0','1','0'])
  expectSequence('work',['0.000','0.050','0.000'])
  expectSequence('hull',['13','14'])
  expectSequence('dead',['0','1'])
  expectSequence('missions',['0','1','0'])
  expectSequence('locked',['True','False'])
  expectSequence(side==='client'?'task_label':'task',['PickUpStackTask','','MoveToTask',''])
  assert.ok(rows.some(r=>/:\d+:2/.test(r[side+'_meals'])), 'No stacked meal')
  assert.ok(last[side+'_meals'].includes('::2'), 'No dropped stack')
}
for (const field of ['object_match','journal_match','cargo_ids_equal','health_match','ballast_match']) {
  assert.equal(last[field],'true',field)
  console.log(field,rows.filter(r=>r[field]==='true').length,'/',rows.length)
}
for (const field of ['meals','cargo_ids','missions','hull','dead','plans']) {
  const diffs = rows.filter(r=>r['client_'+field]!==r['server_'+field])
  console.log(field, diffs.length, 'differences, last at',diffs.at(-1)?.elapsed_s ?? 'none')
  assert.ok(!diffs.some(r=>+r.elapsed_s>300),'Late divergence in '+field)
}
const gaps = rows.map(r=>1000*r.clock_gap_s).sort((a,b)=>a-b)
console.log('Clock gap p95 (ms)',gaps[Math.floor(gaps.length*0.95)])
console.log('PASS Anchor Bay Landing 0.8.0 trial')
