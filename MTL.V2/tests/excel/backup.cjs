// Run only with the disposable PostgreSQL cluster in run.ps1.
const {chromium,webkit}=require('playwright'),path=require('path'),fs=require('fs'),assert=require('node:assert/strict')
const dir=process.env.QUOTE_TEST_OUTPUT
const phase=process.argv[2] || 'after'
const out=path.resolve('artifacts/excel',phase)
fs.mkdirSync(out,{recursive:true})
const base='http://127.0.0.1:55833'
const sql = statement => require('node:child_process').execFileSync(process.env.QUOTE_PSQL,
  ['-XAt','-v','ON_ERROR_STOP=1','-h','127.0.0.1','-p','55832','-U','mtlqa','-d','quotes_web_test'],
  {encoding:'utf8',input:statement,env:{...process.env,PGPASSWORD:fs.readFileSync(path.join(dir,'pw'),'utf8').trim(),PGCLIENTENCODING:'UTF8'}}).trim()
const dist=path.resolve(phase==='before'?'artifacts/excel/before-dist':'src/MTL.Web/dist')
;(async()=>{
const b=process.argv.includes('--webkit') ? await webkit.launch({executablePath:process.env.WEBKIT})
  : await chromium.launch({executablePath:process.env.CHROMIUM,args:['--disable-gpu']})
try{
  const ctx=await b.newContext({serviceWorkers:'block',locale:'vi-VN',viewport:{width:390,height:844}})
  const api=ctx.request
  const token=async()=>({'X-CSRF-TOKEN':(await (await api.get(base+'/api/auth/csrf')).json()).token})
  const login=await api.post(base+'/api/auth/login',{headers:await token(),data:{email:'quote@example.test',password:'Qa!1'+fs.readFileSync(dir+'/pw','utf8').trim()}})
  assert.ok(login.ok(),login.status())
  await ctx.route('**/*',r=>{
    const u=new URL(r.request().url())
    if(u.protocol==='blob:')return r.continue()
    if(u.origin!==base)return r.abort()
    if(u.pathname.startsWith('/api/')||u.pathname.startsWith('/hubs/'))return r.continue()
    let file=path.join(dist,u.pathname)
    if(!file.startsWith(dist+path.sep)||!fs.existsSync(file)||fs.statSync(file).isDirectory())
      file=path.join(dist,u.pathname.startsWith('/mobile')?'mobile/index.html':'index.html')
    return r.fulfill({path:file})
  })
  const p=await ctx.newPage()
  p.on('pageerror',e=>console.error(e.message))
  p.setDefaultTimeout(10000)

  const post=async(path,data)=>api.post(base+'/api/'+path,{headers:await token(),data})
  const auth=async(path,data)=>{
    const res=await post(path,data)
    if(!res.ok())throw Error((await res.text()).slice(0,300))
    return res.json()
  }
  const wait=ms=>new Promise(r=>setTimeout(r,ms))
  const password='Qa!1'+fs.readFileSync(dir+'/pw','utf8').trim()
  const history=async()=>{
    const res=await api.get(base+'/api/backups')
    assert.ok(res.ok(),res.status()+' '+(await res.text()).slice(0,110))
    return res.json()
  }
  const initial=await history()
  assert.ok(initial.ready)
  if(process.argv[2]==='schedule'){
    const when=new Date(Date.now()+80000).toLocaleTimeString('en-GB',{timeZone:'Asia/Ho_Chi_Minh',hour:'2-digit',minute:'2-digit'})
    console.log('Schedule',await auth('backups/schedule',{password,schedule:{...initial.config,enabled:true,hour:when}}))
    const manual=await Promise.all([1,2].map(()=>auth('backups/run',{password})))
    assert.equal(manual[0].id,manual[1].id)
    console.log('PASS concurrent',manual[0])
  }else{
    console.log(initial.items.map(x=>[x.source,x.status,x.stage,x.bytes]))
    const job=initial.items.find(x=>x.source==='Auto'&&x.status==='ready')
    assert.ok(job)
    const link=base+'/api/backups/'+job.id+'/download'
    const authorize='backups/'+job.id+'/authorize-download'
    const {ticket}=await auth(authorize,{password})
    assert.equal((await api.post(link,{form:{ticket}})).status(),400)
    const file=await api.post(link,{headers:await token(),form:{ticket}})
    assert.equal((await api.post(link,{headers:await token(),form:{ticket}})).status(),403)
    assert.equal(require('node:crypto').createHash('sha256').update(await file.body()).digest('hex'),job.sha)
    assert.equal((await file.body()).length,job.bytes)
    assert.equal(file.status(),200)
    assert.match(file.headers()['cache-control'],/no-store/)
    assert.match(file.headers()['content-disposition'],/attachment/)
    fs.writeFileSync(dir+'/download.mtlb',await file.body())
    fs.writeFileSync(dir+'/digest',job.sha)
    await auth('backups/schedule',{password,schedule:{...initial.config,enabled:false}})
    assert.equal((await post(authorize,{password:'invalid'})).status(),403)
    console.log('PASS protected download')
  }
}finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1})
