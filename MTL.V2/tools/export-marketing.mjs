// Read-only bridge from the local Video Dashboard. No media, secrets or job logs.
import { readFileSync, writeFileSync, mkdirSync } from 'node:fs'
import { join } from 'node:path'
const root=process.argv[2] || 'E:/Codex/EditVideo'
const read=path=>readFileSync(join(root,path),'utf8').replace(/^\uFEFF/,'')
const json=path=>JSON.parse(read(path))
const data=name=>json('mtl-video-dashboard/data/'+name+'.json')
const campaigns=data('campaigns').campaigns, overrides=data('overrides'), items=data('content-items')
const catalog=json('MTL-Video-Library/catalog.json')
const norm=s=>s.normalize('NFC').toLowerCase().replace(/[^\p{L}\p{N}]/gu,'')
const rows=[], used=new Set()
for(const c of campaigns){
  rows.push({kind:'campaign',external:c.id,title:c.name,goal:c.objective||'',audience:c.audience||'',
    platform:c.platforms?.join(', ')||'',brief:c.description||'',day:c.startDate||null,
    state:({ACTIVE:'active',PAUSED:'paused'})[c.status]||'archived'})
  if(c.sourceType==='LEGACY_CALENDAR'){
    for(const line of read('content-series-laptop-hardware-30-days/calendar.md').split(/\r?\n/)){
      const [,date,topic,hook,points,cta]=line.split('|').map(x=>x.trim())
      const m=date?.match(/^(\d+)\s+—\s+(\d\d)\/(\d\d)$/)
      if(!m)continue
      const year=+c.startDate.slice(0,4)+Number(+m[3]<+c.startDate.slice(5,7))
      items.push({id:'day-'+m[1].padStart(2,'0'),campaignId:c.id,scheduledDate:year+'-'+m[3]+'-'+m[2],
        topic,hook,keyPoints:points.split(';'),cta})
    }
  }
}
for(const base of items){
  const x={...base,...overrides[base.id]}
  const video=catalog.find(v=>[norm(base.topic),norm(x.topic)].includes(norm(v.title)))
  if(video)used.add(video.slug)
  rows.push({kind:'item',title:x.topic,external:base.campaignId+'/'+base.id,parent:base.campaignId,
    day:x.scheduledDate||null,state:video?'review':x.scheduledDate?'planned':'idea',
    delivery:video?video.slug+' · '+video.status:'',
    brief:[x.hook,...(x.keyPoints||[]),x.cta,x.productionStatus,x.publicationStatus].filter(Boolean).join('\n'),
    social:[...(x.socialTitles||[]),x.caption,x.hashtags?.join(' ')].filter(Boolean).join('\n')})
}
const extra=catalog.filter(v=>!used.has(v.slug))
if(extra.length)rows.push({kind:'campaign',external:'library',title:'Thư viện video đã dựng',state:'active'})
for(const v of extra)rows.push({kind:'item',parent:'library',external:'video/'+v.slug,title:v.title,
  state:'review',delivery:v.slug+' · '+v.status,brief:'Ngày dựng '+v.completedDate})
mkdirSync('data',{recursive:true})
writeFileSync('data/marketing-import.json',JSON.stringify(rows,null,2))
console.log({campaigns:rows.filter(x=>x.kind==='campaign').length,items:items.length,video:catalog.length,extra:extra.length})
