// Only run against a local, built Web image with a 401 test API. No store data.
const assert = require('node:assert/strict')
const http = require('node:http')
const {chromium, webkit} = require('playwright')
const {once} = require('node:events')

async function run(engine) {
  const port = Number(process.env.PWA_TEST_PORT || 55954)
  const origin = 'http://127.0.0.1:' + port
  for (const path of ['/sw.js','/mobile/sw.js','/pwa-worker','/mobile/pwa-worker',
    '/mobile/manifest.webmanifest','/pwa-release','/sales','/mobile/']) {
    const r = await fetch(origin+path)
    assert.equal(r.status,200,path)
    assert.match(r.headers.get('cache-control'),/no-store/,path)
    if (/worker|sw\.js/.test(path)) assert.match(r.headers.get('content-type'),/javascript/)
  }

  // Reproduce a public proxy with both a stale worker AND a cached 404.
  const proxy = http.createServer((req,res) => {
    const path = req.url.split('?')[0]
    if (path === '/sw.js') return res.writeHead(404).end()
    if (path === '/mobile/sw.js') {
      res.writeHead(200,{'Content-Type':'application/javascript','Cache-Control':'max-age=86400'})
      return res.end("self.addEventListener('fetch', e=>{if(e.request.mode==='navigate')e.respondWith(new Response('stale offline',{headers:{'Content-Type':'text/html'}}))})")
    }
    if (path === '/setup') return res.writeHead(200,{'Content-Type':'text/html'}).end('QA')
    if (req.method !== 'GET') return res.writeHead(405).end()
    const fwd=http.get({host:'127.0.0.1',port,path:req.url},r=>{
      res.writeHead(r.statusCode,r.headers)
      r.pipe(res)
    })
    fwd.on('error',()=>res.writeHead(502).end())
  })
  proxy.listen(0,'127.0.0.1')
  await once(proxy,'listening')
  const target='http://127.0.0.1:'+proxy.address().port
  let browser
  try {
    browser=await engine.launch(engine===chromium ? {executablePath:process.env.CHROMIUM,args:['--disable-gpu']} : {executablePath:process.env.WEBKIT})
    const context=await browser.newContext({isMobile:true,hasTouch:true,viewport:{width:390,height:844}})
    context.setDefaultTimeout(12000)
    const page=await context.newPage()
    const legacy=await context.newPage()
    await legacy.addInitScript(()=>Object.defineProperty(navigator,'standalone',{value:true}))
    await page.goto(target+'/setup')
    await page.evaluate(async()=>{
      const r = await navigator.serviceWorker.register('/mobile/sw.js?v=previous',{scope:'/mobile/'})
      if (!r.active) await new Promise(resolve=>{
        const w = r.installing||r.waiting
        w.addEventListener('statechange',()=>{ if(w.state==='activated')resolve() })
      })
    })
    await legacy.goto(target+'/mobile/#/sales')
    await legacy.getByText('stale offline').waitFor()
    await page.goto(target+'/sales')
    const field=page.locator('input[type=password]').first()
    await field.fill('test-draft')
    await page.waitForFunction(async()=> {
      const rs=await navigator.serviceWorker.getRegistrations()
      return rs.length===2 && rs.every(r=>r.active?.scriptURL.startsWith(r.scope+'pwa-worker?'))
    })
    await legacy.reload()
    await legacy.locator('input[type=password]').first().waitFor()
    assert.equal(await legacy.evaluate(()=>history.state.usr.document),'/sales')
    assert.equal(await legacy.evaluate(()=>location.pathname),'/mobile/')
    assert.equal(await legacy.evaluate(()=>navigator.serviceWorker.controller.scriptURL.split('?')[0]),target+'/mobile/pwa-worker')
    const link=await context.newPage()
    await link.goto(target+'/mobile/#/sales/quotes?new=1')
    await link.locator('input[type=password]').first().waitFor()
    assert.equal(await link.evaluate(()=>history.state.usr.document),'/sales/quotes?new=1')
    assert.equal(await link.evaluate(()=>location.pathname),'/login')
    assert.equal(await field.inputValue(),'test-draft')
    console.log(engine.name(),'PASS stale legacy, parallel client, canonical login, installed login and deep link')
    if(engine===chromium){
      for(const [tab,url] of [[link,'/sales'],[legacy,'/mobile/#/sales']]){
        await tab.goto('about:blank')
        await context.setOffline(true)
        await tab.goto(target+url)
        await tab.getByText('Không có kết nối').waitFor()
        await context.setOffline(false)
        await tab.locator('input[type=password]').first().waitFor()
        assert.equal(await tab.evaluate(()=>history.state.usr.document),'/sales')
      }
      console.log('PASS offline and automatic recovery, both scopes')
    }
    assert.equal(await field.inputValue(),'test-draft')
    assert.deepEqual(await page.evaluate(()=>caches.keys()),[])
  } finally {
    await browser?.close()
    proxy.close()
    proxy.closeAllConnections()
  }
}
run(process.argv.includes('--webkit')?webkit:chromium).catch(e=>{console.error(e);process.exitCode=1})
