import test from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { runInNewContext } from 'node:vm'
import { installPwaUpdates, updateScopes } from '../src/pwaUpdates.ts'

const origin = 'https://mtl.test'
const registration = (scope, script = 'sw.js?v=0.1.52') => ({
  scope:origin + scope, active:{scriptURL:origin + scope + script},
})

test('repair the installed scope from /sales but do not create both on clean installs', () => {
  assert.deepEqual(updateScopes([],origin,false), ['/'])
  assert.deepEqual(updateScopes([],origin,true), ['/mobile/'])
  assert.deepEqual(updateScopes([registration('/mobile/')],origin,false), ['/','/mobile/'])
  assert.deepEqual(updateScopes([registration('/')],origin,true), ['/','/mobile/'])
  const both = [registration('/'),registration('/mobile/','pwa-worker?v=new')]
  assert.deepEqual(updateScopes(both,origin,true), ['/','/mobile/'])
})

test('never replace another app or a non-MTL installing or waiting worker', () => {
  const other = registration('/','unrelated.js')
  const mtl = registration('/mobile/')
  assert.deepEqual(updateScopes([other,mtl],origin,false), ['/mobile/'])
  for (const key of ['installing','waiting']) {
    assert.deepEqual(updateScopes([other,{...mtl,[key]:other.active}],origin,true), [])
  }
  assert.deepEqual(updateScopes([registration('/app/')],origin,false), ['/'])
})

test('worker activates and takes control without navigating live documents', async () => {
  const handlers={}, calls=[]
  runInNewContext(readFileSync(new URL('../public/mobile/sw.js',import.meta.url),'utf8'),{
    self:{
      addEventListener:(type,fn)=>{handlers[type]=fn},
      skipWaiting:async()=>calls.push('install'),
      clients:{claim:async()=>calls.push('activate')},
    }
  })
  for (const type of ['install','activate']) {
    let work
    handlers[type]({waitUntil:p=>{work=p}})
    assert.ok(work)
    await work
  }
  assert.deepEqual(calls,['install','activate'])
})

test('resume upgrades an untouched list but never a draft or a list edited during the check',async t=>{
  const handlers = {}, calls = [], registrations = []
  let reloads=0,editing=false,onFetch=()=>{}
  const listen = (name,fn)=>{handlers[name]=fn}
  const mock = (name,value)=>{
    const before=Object.getOwnPropertyDescriptor(globalThis,name)
    Object.defineProperty(globalThis,name,{configurable:true,value})
    t.after(()=>{ if(before) Object.defineProperty(globalThis,name,before); else delete globalThis[name] })
  }
  const pending = registration('/mobile/')
  mock('navigator',{onLine:true,serviceWorker:{
    getRegistrations:async()=>[pending],
    register:async (url,opt)=>{
      registrations.push([url,opt.scope,opt.updateViaCache])
      if (registrations.length===1) throw new Error('prior origin')
    },
  }})
  mock('window',{addEventListener:listen})
  mock('document',{hidden:false,addEventListener:listen,
    querySelector:query=>query.includes('data-page')?{}:editing?{}:null})
  const location={origin,pathname:'/mobile/',search:'',hash:'#/sales',reload(){reloads++}}
  mock('location',location)
  mock('fetch',async (path,options)=>{
    calls.push([path,options.cache,options.credentials])
    onFetch()
    return Response.json({builtAt:'2026-12-26T11:00:00Z'})
  })
  installPwaUpdates(true,'test','2026-12-25T11:00:00Z')
  await new Promise(resolve=>setImmediate(resolve))
  assert.equal(registrations.length,2)
  assert.match(registrations[0][0],/^\/mobile\/pwa-worker\?v=test&build=/)
  assert.match(registrations[1][0],/^\/mobile\/sw\.js\?v=test&build=/)
  assert.ok(registrations.every(([,scope,cache])=>scope==='/mobile/' && cache==='none'))
  assert.equal(reloads,0)
  editing=true
  await handlers.online()
  assert.equal(reloads,0)
  assert.equal(calls.length,0)
  assert.equal(registrations.length,3)
  editing=false
  await handlers.visibilitychange()
  assert.deepEqual(calls,[['/pwa-release','no-store','omit']])
  assert.equal(reloads,1)
  location.hash='#/sales?voice=new'
  await handlers.online()
  assert.equal(reloads,1)
  location.hash='#/sales'
  onFetch=()=>handlers.input()
  await handlers.visibilitychange()
  await handlers.online()
  assert.equal(calls.length,2)
  assert.equal(reloads,1)
})
