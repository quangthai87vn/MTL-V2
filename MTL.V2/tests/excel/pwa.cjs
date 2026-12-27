// Serve the actual release worker locally and use synthetic, non-sensitive sentinel responses.
const { chromium }=require('playwright')
const http=require('node:http'),fs=require('node:fs'),assert=require('node:assert/strict')
const server=http.createServer((req,res)=>{
  if(['/sw.js','/mobile/sw.js'].includes(req.url)){
    res.setHeader('Content-Type','text/javascript')
    return res.end(fs.readFileSync('src/MTL.Web/public'+req.url))
  }
  if(req.url.startsWith('/api/')){
    res.setHeader('Cache-Control','private, no-store')
    return res.end('test-only')
  }
  res.setHeader('Content-Type','text/html')
  res.end('worker check')
})
server.listen(0,'127.0.0.1',async()=>{
  const b=await chromium.launch({executablePath:process.env.CHROMIUM})
  try{
    for(const scope of ['/','/mobile/']){
      const p=await b.newPage({viewport:{width:390,height:844}})
      await p.goto('http://127.0.0.1:'+server.address().port+scope)
      await p.evaluate(async s=>{
        await navigator.serviceWorker.register(s+'sw.js',{scope:s})
        await navigator.serviceWorker.ready
      },scope)
      await p.reload()
      await p.waitForFunction(()=>!!navigator.serviceWorker.controller)
      const stats=await p.evaluate(async()=>{
        const files=await Promise.all(['/api/exports/a?download=true','/api/backups/b/download'].map(async(path,i)=>{
          const r=await fetch(path,{method:i?'POST':'GET'})
          return r.text()
        }))
        return [files,await caches.keys()]
      })
      assert.deepEqual(stats,[['test-only','test-only'],[]])
      console.log('PASS no CacheStorage',scope)
    }
  }catch(e){console.error(e);process.exitCode=1}
  finally{server.close();await b.close()}
})
