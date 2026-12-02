// Run only after stopping this harness's own SQL broker, while its Web is still alive.
import fs from 'node:fs';
import path from 'node:path';
const [base,root] = process.argv.slice(2);
if(!/^http:\/\/127\.0\.0\.1:\d+$/.test(base))throw Error('Loopback only');
const previous=JSON.parse(fs.readFileSync(path.join(root,'app-engine-results.json'),'utf8'));
const prefix=base+'/api/remote-database/profiles/'+previous.profile;
const cat=await (await fetch(prefix+'/queries?operation=DataRead&expectedRevision=1')).json();
const review={expectedRevision:1,operation:'DataRead',queryId:'customer-range',parameters:{minimum:1,maximum:3},catalogVersion:cat.catalogVersion,catalogRevision:cat.catalogRevision};
async function post(route,body){return fetch(prefix+route,{method:'POST',headers:{'Content-Type':'application/json',Origin:base},body:JSON.stringify(body)});}
const r=await post('/review',review);
if(r.status!==200)throw Error('Local review unavailable');
const approved=await r.json();
const response=await post('/execute',{...review,reviewToken:approved.reviewToken});
const body=await response.json();
const checks=[{name:'Unavailable real source returns provider failure/timeout',passed:[502,504].includes(response.status)},
 {name:'No stale/partial rows on unavailable source',passed:!body.rows&&!!body.error}];
fs.writeFileSync(path.join(root,'source-unavailable.json'),JSON.stringify({checks,status:response.status},null,2));
if(checks.some(c=>!c.passed))throw Error('Source failure check failed');
console.log('Real source unavailable: 2/2 checks passed');
