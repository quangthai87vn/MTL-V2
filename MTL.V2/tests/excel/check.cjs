// Run only with the disposable PostgreSQL cluster in run.ps1.
const {chromium,webkit}=require('playwright'),path=require('path'),fs=require('fs'),assert=require('node:assert/strict')
const dir=process.env.QUOTE_TEST_OUTPUT
const phase=process.argv[2] || 'after'
const out=path.resolve('artifacts/excel',phase)
fs.mkdirSync(out,{recursive:true})
const base=process.env.QA_RESTORED?'http://127.0.0.1:55836':'http://127.0.0.1:55833'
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
  const invoice=sql('select "Id" from "SalesInvoices" where "Number" not like \'QA-%\' limit 1')
  const device=sql('select "Id" from "RepairOrders" order by "Id" limit 1')
  const photo=base+'/api/sales/'+invoice+'/intake-photos/'+device+'/0'
  if(!(await api.get(photo)).ok()){
    const image=await p.evaluate(()=>document.createElement('canvas').toDataURL('image/jpeg'))
    const put=await api.put(photo,{headers:await token(),data:{image}})
    assert.ok(put.ok(),put.status())
    fs.writeFileSync(path.join(dir,'photo.jpg'),(await (await api.get(photo)).body()))
  }
  for(const [name,kind,filters,n] of [['trade','trade',{},16],['products','products',{},2109],['stock','products',{stock:'in_stock'},433],['both','both',{},8418]]){
    const data={kind,filters,scope:'filtered',details:true}
    const pre=await auth('exports/preview',data)
    console.log(name,pre)
    assert.equal(pre.count,n)
    const job=await auth('exports',data)
    assert.equal((await auth('exports',data)).id,job.id)
    const url=base+'/api/exports/'+job.id
    for(let i=0;i<240;i++){
      await wait(1000)
      const status=await (await api.get(url)).json()
      if(['queued','running'].includes(status.state)) continue
      console.log(status)
      assert.equal(status.state,'ready')
      const file=await api.get(url+'?download=true')
      assert.match(file.headers()['cache-control'],/no-store/)
      fs.writeFileSync(path.join(out,name+'.xlsx'),await file.body())
      break
    }
    assert.ok(fs.existsSync(path.join(out,name+'.xlsx')))
  }
}finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1})
