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
  for(const width of [390,860,1366,1920]){
    await p.setViewportSize({width,height:width===390?844:1000})
    for(const page of ['trade-ins','products','sales']){
      await p.goto(base+'/'+page)
      await p.waitForFunction(label=>document.body.innerText.includes(label),page==='products'?'2.109':page==='sales'?'8.418':'78.090.000',{timeout:60000})
      if(page==='trade-ins')await p.getByText('Minh Anh',{exact:true}).first().waitFor({timeout:40000})
      await p.waitForTimeout(700)
      const info=await p.evaluate(()=>[document.documentElement.scrollWidth,document.body.innerText.slice(-180)])
      console.log(width,page,...info)
      await p.screenshot({path:path.join(out,page+'-'+width+'.png')})
      assert.ok(info[0]<=width+2)
    }
  }
}finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1})
