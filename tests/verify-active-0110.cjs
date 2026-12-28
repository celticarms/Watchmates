// Run against the private test logs. Only relative times and aggregate metrics are exported.
const fs=require('node:fs'),assert=require('node:assert/strict')
function rows(name){return fs.readFileSync(name,'utf8').trim().split(/\r?\n/)}
function analyze(dir,complete=false){
 const client=rows(dir+'/client.csv').map(s=>s.split(',')).filter(r=>r.length>=42)
 const actions=rows(dir+'/actions.csv').map(s=>s.split(',')).filter(r=>+r[0]<600000)
 const log=rows(dir+'/host.txt')
 const origin=+client[0][0]
 const elapsed=+client.at(-1)[1]
 const saves=[]
 let before=null,capture=null
 for(const l of log){
   if(l.startsWith('MEASURE '))before=+l.slice(8).split(',')[0]
   if(l.startsWith('Capture started')&&before)capture=before
   if(l.startsWith('Checkpoint ')&&capture){
     const t=capture-origin
     if(t<600000)saves.push([capture,parseInt(l.split(' in ')[1])])
     capture=null
   }
 }
 const host=log.filter(l=>l.startsWith('MEASURE ')).map(l=>l.slice(8).split(','))
 const deltas=[]
 for(let i=1;i<host.length;i++)deltas.push([+host[i-1][0],host[i][0]-host[i-1][0]])
 const gaps=[]
 let prev=0
 for(let i=1;i<client.length&&client[i][1]<=600000;i++){
   const r=client[i]
   assert(+r[18]>=+client[i-1][18])
   if(r[18]!==client[i-1][18]){
     gaps.push([prev,r[1]-prev])
     prev=+r[1]
   }
 }
 const latency=[],travel=[],attempts=[]
 for(let i=0;i<actions.length;i++){
   const [at,type,x,y,seq]=actions[i]
   if(type==='priority'){
     const next=actions[i+1]
     if(next?.[1]==='ack'&&next[2]===x&&+next[4]>+seq)latency.push(next[0]-at)
     attempts.push(+x)
   }
   if(type==='move'){
     const reached=client.find(r=>+r[1]>+at&&r[1]-at<10000&&+r[18]>+seq&&
         Math.hypot(r[8]-r[16]-x,r[9]-r[17]-y)<.25)
     travel.push(reached?reached[1]-at:null)
   }
 }
 const checkpoints=saves.map(([t,ms])=>{
   const nearby=deltas.filter(([at])=>Math.abs(at-t)<2000)
   return [ms,Math.max(...nearby.map(r=>r[1]))]
 })
 const p=(a,f)=>[...a].sort((x,y)=>x-y)[Math.ceil(f*a.length)-1]
 if(complete){
   assert(elapsed>=600000)
   assert.equal(saves.length,10)
   assert.equal(attempts.length,60)
   assert.equal(travel.length,60)
   assert.equal(+client.at(-1)[4],+client[0][4])
   assert.equal(latency.length,60)
   assert.equal(travel.filter(Boolean).length,60)
   assert(checkpoints.every(r=>r[1]<500),'Host stalled near a checkpoint')
 }
 return {elapsed,checkpoints,stalls:gaps.filter(r=>r[1]>=500),attempts:attempts.length,confirmed:latency.length,
   ackMs:[p(latency,.5),p(latency,.95),Math.max(...latency)],moves:travel.length,arrivals:travel.filter(Boolean).length,
   travelMs:p(travel.filter(Boolean),.5)}
}
module.exports=analyze
if(require.main===module)console.log(analyze(process.argv[2]||'.tools/hh110',process.argv.includes('--complete')))

