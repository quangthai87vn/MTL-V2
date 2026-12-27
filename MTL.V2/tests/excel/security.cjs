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
  const invoice=sql('select "Id" from "SalesInvoices" where "Number" not like \'QA-%\' limit 1')
  const employee=await b.newContext()
  const other=employee.request
  const headers=async()=>({'X-CSRF-TOKEN':(await (await other.get(base+'/api/auth/csrf')).json()).token})
  assert.ok((await other.post(base+'/api/auth/login',{headers:await headers(),data:{email:'limited@example.test',password:'Qa!1'+fs.readFileSync(dir+'/pw','utf8').trim()}})).ok())
  const submit=async data=>other.post(base+'/api/exports',{headers:await headers(),data})
  const standard={kind:'products',details:true,scope:'filtered',filters:{stock:'in_stock'}}
  assert.equal((await submit({...standard,kind:'trade'})).status(),202)
  assert.equal((await submit({...standard,scope:'all',confirm:true})).status(),403)
  assert.equal((await other.get(base+'/api/backups')).status(),403)
  const sku=sql('select "Id" from "Products" limit 1')
  assert.equal((await post('exports/preview',{...standard,scope:'selected',ids:[sku,invoice]})).status(),403)
  const job=await (await submit({...standard,scope:'selected',ids:[sku]})).json()
  const url=base+'/api/exports/'+job.id+'?download=true'
  assert.equal((await api.get(url)).status(),404)
  for(let i=0;i<30;i++){
    await wait(900)
    const res=await other.get(url)
    if(res.ok()){
      fs.writeFileSync(path.join(out,'limited.xlsx'),await res.body())
      break
    }
  }
  assert.ok(fs.existsSync(path.join(out,'limited.xlsx')))
  const permission=' where "ClaimValue"=$$products.read$$ and "RoleId" in (select "Id" from "AspNetRoles" where "Name"=$$Sales$$)'
  try{
    sql('update "AspNetRoleClaims" set "ClaimValue"=$$test.disabled$$'+permission)
    assert.equal((await other.get(url)).status(),403)
    assert.equal((await submit(standard)).status(),403)
  }finally{
    sql('update "AspNetRoleClaims" set "ClaimValue"=$$products.read$$'+permission.replace('products.read','test.disabled'))
  }
  console.log('PASS permissions, other owner, selected IDs, revocation')
  const uri=base+'/api/sales/'+invoice
  const doc=await (await api.get(uri)).json()
  if (doc.paidAmount===300000){
    const banks=await (await api.get(base+'/api/sales/payment-accounts')).json()
    const bank=banks.find(x=>x.bankName)
    const body={invoiceVersion:doc.concurrencyToken,expectedBalance:700000,cash:200000,transfer:500000,bankId:bank.id,receivedAtUtc:new Date(Date.now()-2000).toISOString(),reason:'Thu tại quầy thử'}
    const res=await api.post(uri+'/collections',{headers:{...await token(),'Idempotency-Key':require('crypto').randomUUID()},data:body})
    if(!res.ok())throw Error(res.status()+' '+(await res.text()).slice(0,250))
  }
  const paid=await auth('exports',{...standard,kind:'repair',filters:{search:doc.number}})
  for(let i=0;i<30;i++){
    await wait(800)
    const resp=await api.get(base+'/api/exports/'+paid.id+'?download=true')
    if(resp.ok()){
      fs.writeFileSync(path.join(out,'paid.xlsx'),await resp.body())
      console.log('PASS collection saved and exported')
      return
    }
  }
  throw Error('payment export timeout')
}finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1})
