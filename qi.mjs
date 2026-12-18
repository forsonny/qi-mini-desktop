import {spawn,spawnSync} from 'node:child_process'
import {createConnection} from 'node:net'
import {existsSync,readFileSync,writeFileSync} from 'node:fs'
import {join} from 'node:path'
import {createInterface} from 'node:readline'
import {fileURLToPath} from 'node:url'
const root=fileURLToPath(new URL('.',import.meta.url))
const ps=join(process.env.SystemRoot,'System32','WindowsPowerShell','v1.0','powershell.exe')
const nativeWorker=join(root,'bin','QiWorker.exe')
const operations='status windows inspect capture overlay tile launch invoke click set toggle select scroll focus move drag type paste key hotkey resize photoshopSelect'.split(' ')
const overlayItemSpec={
 type:'object',
 properties:{
  rect:{type:'array',items:{type:'integer'},minItems:4,maxItems:4},
  id:{type:'string'},find:{type:'string'},label:{type:'string'},
  color:{type:'string'},style:{enum:['box','pulse','arrow']}
 },
 additionalProperties:false
}
const fields={
 op:{enum:operations},mode:{enum:['background','virtual','child','physical']},
 ...Object.fromEntries('window document find expect id text key modifiers exe note'.split(' ').map(k=>[k,{type:'string'}])),
 ...Object.fromEntries('annotate ocr interactive values changed clear'.split(' ').map(k=>[k,{type:'boolean'}])),
 ...Object.fromEntries(['limit','depth','count'].map(k=>[k,{type:'integer',minimum:0}])),
 quality:{type:'integer',minimum:1,maximum:100},
 ttlMs:{type:'integer',minimum:0,maximum:60000},
 ...Object.fromEntries(['at','to','crop','rect','watch'].map(k=>{const n=['at','to'].includes(k)?2:4;return [k,{type:'array',items:{type:'integer'},minItems:n,maxItems:n}]})),
 backend:{enum:['auto','window']},
 format:{enum:['png','jpeg']},
 crops:{type:'array',items:{type:'integer'},minItems:4,maxItems:32},
 points:{type:'array',items:{type:'integer'},minItems:2,maxItems:128},
 items:{type:'array',items:overlayItemSpec,minItems:1,maxItems:12},
 windows:{type:'array',items:{type:'string'},minItems:2,maxItems:4},
 layout:{enum:['horizontal','vertical','grid']},
 button:{enum:['left','middle','right']},direction:{enum:['up','down']}
}
const spec={type:'object',properties:fields,required:['op'],additionalProperties:false}
const tools=[
 {name:'qi_desktop',description:'Qi Mini Desktop for native Windows UI. Default background. Get a window token with windows. For preferChildFor actions use a separately authorized child instance with fresh tokens and controls. Stop on warnings. Never replay sent actions. Default to compound background set/click using find for an exact unique name or automation ID, or an inspected id. Set verifies the value. Click returns observedName when available. Supply expect to verify the resulting name. Use qi_batch for related steps. Use overlay (click-through, non-activating visual highlights/arrows/note, or clear:true) to guide the user without touching mouse or focus. Use tile (windows:[tok1,tok2,...], optional layout horizontal|vertical|grid) to arrange 2-4 windows side-by-side without overlap for multi-app work. For custom controls capture first, then use standalone mode virtual move/click at or drag at/to. Verify visually before continuing. For Photoshop rectangular selections use standalone background photoshopSelect with exact document file path and rect x,y,width,height in document pixels. Never replay uncertain input. Child uses a separate signed-in viewer. Child clicks support expect for the resulting name. Child watch [x,y,width,height] checks a visible change only. Child drag points are intermediate x,y pairs in a flat array. Physical requires explicit user approval and local confirmation, and aborts immediately on physical mouse movement or double-Escape. at/to are window pixels. Capture automatically tries GPU frames (set backend to window to force PrintWindow, format to jpeg with optional quality 1-100 for smaller payloads). Use capture with crops (flat x,y,width,height groups) for up to eight regions from one frame. Add changed to omit unchanged images. ocr uses built-in Windows OCR and returns ocr text plus word rects in window pixels. Capture may contain private content. Never use for credentials. Inspect effects not already verified.',inputSchema:spec},
 {name:'qi_batch',description:'Default to one batch for related background actions. Use set and click with find or id. Supply expect for a known resulting click name. Run up to 8 background or child operations sequentially. Check preferChildFor before batching. Same-window child batches stop on focus changes, errors or warnings. Check actual results before continuing. No automatic retry or rollback.',inputSchema:{type:'object',properties:{steps:{type:'array',items:spec,minItems:1,maxItems:8}},required:['steps'],additionalProperties:false}}
]
let worker,localSession,pipeConn,pipePath
const cache=new Map(),regionCache=new Map(),childCaps=new Map()
function checkOverlayItem(item){
 if(!item||typeof item!=='object'||Array.isArray(item))throw Error('Invalid overlay item')
 for(const [k,v] of Object.entries(item)){
  const f=overlayItemSpec.properties[k]
  if(!f)throw Error('Unknown overlay item field '+k)
  if(f.enum?!f.enum.includes(v):f.type==='array'?(!Array.isArray(v)||v.length!==4||!v.every(Number.isSafeInteger)||v[2]<1||v[3]<1):typeof v!==f.type)throw Error('Invalid overlay item '+k)
 }
 if(!item.rect&&!item.id&&!item.find)throw Error('Overlay item requires rect, id, or find')
}
function check(q){
 if(!q||!operations.includes(q.op))throw Error('Unknown operation')
 for(const [key,value] of Object.entries(q)){
  if(!Object.hasOwn(fields,key))throw Error('Unknown field '+key)
  const f=fields[key]
  if(f.enum?!f.enum.includes(value):f.type==='array'?(f.items.type==='object'?(!Array.isArray(value)||value.length<f.minItems||value.length>f.maxItems):f.items.type==='string'?(!Array.isArray(value)||value.length<f.minItems||value.length>f.maxItems||!value.every(s=>typeof s==='string'&&s.length>0)):(!Array.isArray(value)||value.length<f.minItems||value.length>f.maxItems||value.length%2!==0||!value.every(Number.isSafeInteger))):f.type==='integer'?(!Number.isSafeInteger(value)||value<(f.minimum??0)||(f.maximum!==undefined&&value>f.maximum)):typeof value!==f.type)throw Error('Invalid '+key)
 }
 if(q.items)for(const item of q.items)checkOverlayItem(item)
 if(q.op==='tile'){
  if(!['background','child'].includes(q.mode??'background'))throw Error('Tile supports background or child mode only')
  if(!q.windows||Object.keys(q).some(k=>!['op','mode','windows','layout'].includes(k)))throw Error('Tile requires windows (2-4) and optional layout')
  return
 }
 if(q.windows!==undefined||q.layout!==undefined)throw Error('Use windows and layout only with tile')
 if(q.op==='overlay'){
  if(!['background','child'].includes(q.mode??'background'))throw Error('Overlay supports background or child mode only')
  if(!q.clear&&!q.items&&!q.note)throw Error('Overlay requires items, note, or clear')
  if(Object.keys(q).some(k=>!['op','mode','window','items','note','ttlMs','clear'].includes(k)))throw Error('Unexpected field for overlay')
  if(q.items&&!q.window&&q.items.some(i=>!i.rect))throw Error('Overlay id/find requires window')
  return
 }
 if(q.clear!==undefined||q.items!==undefined||q.note!==undefined||q.ttlMs!==undefined)throw Error('Use overlay fields only with overlay')
 if(q.mode==='virtual'){
  if(!['move','click','drag'].includes(q.op)||!q.window||!q.at||(q.op==='drag')!==!!q.to||Object.keys(q).some(k=>!['mode','op','window','at','to'].includes(k)))throw Error('Virtual input requires window and at, plus to for drag only')
 }
 if(q.op==='photoshopSelect'&&((q.mode??'background')!=='background'||!q.window||!q.document||!q.rect||Object.keys(q).some(k=>!['mode','op','window','document','rect'].includes(k))))throw Error('Use background photoshopSelect with window, document and rect')
 if(q.op==='set' && q.text===undefined)throw Error('Missing text')
 if((q.backend||q.format||q.quality!==undefined)&&q.op!=='capture')throw Error('Use backend, format, and quality only for capture')
 if(q.quality!==undefined&&q.format!=='jpeg')throw Error('Use quality only with format jpeg')
 if(q.crops&&(q.op!=='capture'||q.crop||q.ocr||q.annotate||q.crops.length%4||q.crops.some(n=>n<0||n>2147483647)))throw Error('Use crops with plain capture and 1-8 rectangles')
 if(q.points&&(q.mode!=='child'||q.op!=='drag'||!q.at||!q.to))throw Error('Use points only on child drags with at and to')
 if(q.watch&&(q.mode!=='child'||!['click','drag','key','hotkey','type'].includes(q.op)||q.expect!==undefined))throw Error('Expected a child input with a watch rectangle and no expect')
 if(q.expect!==undefined&&(!q.expect||q.op!=='click'||!(q.mode==='child'?q.at||q.id:(q.mode??'background')==='background'&&(q.id||q.find))))throw Error('Expected a background control or child click with a nonempty expected name')
 if(q.op==='click' && (q.id||(q.mode??'background')==='background'&&q.find) && (q.at||q.button||q.modifiers||q.count))throw Error('Use either a control or pointer options')
 if(q.count!==undefined&&![1,2].includes(q.count))throw Error('Count must be 1 or 2')
}
function send(q,pipe){
 return new Promise((resolve,reject)=>{
  let input,output,source
  if(pipe){
   if(pipeConn&&(pipeConn.destroyed||!pipeConn.writable||pipePath!==pipe)){
    try{pipeConn.destroy()}catch{}
    pipeConn=null;pipePath=null
   }
   if(!pipeConn){
    const conn=createConnection(pipe)
    conn.setEncoding('utf8')
    conn.on('close',()=>{if(pipeConn===conn){pipeConn=null;pipePath=null}})
    conn.on('error',()=>{if(pipeConn===conn){pipeConn=null;pipePath=null}})
    pipeConn=conn;pipePath=pipe
   }
   source=input=output=pipeConn
  }else{
   if(!worker||worker.killed){
    const useNative=existsSync(nativeWorker)
    worker=useNative
     ?spawn(nativeWorker,[],{windowsHide:true,stdio:['pipe','pipe','inherit']})
     :spawn(ps,['-NoProfile','-NonInteractive','-STA','-File',join(root,'src','Worker.ps1')],{windowsHide:true,stdio:['pipe','pipe','inherit']})
    worker.stdin.on('error',()=>{})
    worker.stdout.setEncoding('utf8')
   }
   source=worker;input=worker.stdin;output=worker.stdout
  }
  let raw='',done=false
  const finish=(err,result)=>{
   if(done)return
   done=true;clearTimeout(timer)
   output.off('data',data);source.off('close',closed);source.off('error',failed)
   if(err){
    if(pipe){try{source.destroy()}catch{};if(pipeConn===source){pipeConn=null;pipePath=null}}
    else{try{source.kill()}catch{}}
   }
   if(err)reject(err);else resolve(result)
  }
  const failed=e=>finish(e)
  const closed=()=>failed(Error('Desktop worker closed. Check result before retrying.'))
  const data=part=>{
   raw+=part
   const nl=raw.indexOf('\n')
   if(nl>=0){
    try{finish(null,JSON.parse(raw.slice(0,nl)))}catch{failed(Error('Invalid desktop reply'))}
   }
  }
  const timer=setTimeout(()=>failed(Error('Operation timed out. Verify state before retrying.')),q.mode==='physical'?90000:30000)
  source.once('error',failed);source.once('close',closed)
  output.on('data',data)
  input.write(JSON.stringify(q)+'\n')
 })
}
async function childPipe(){
  localSession??=(await send({op:'status'})).session
  let info
  try{info=readFileSync(join(process.env.LOCALAPPDATA,'QiMiniDesktop','viewer-'+localSession+'.txt'),'utf8').split('\n')}catch{throw Error('Open Qi Mini Desktop and wait for child sign-in. Host input will not be used.')}
  if(!/^QiMini-[a-f0-9]{32}$/.test(info[0])||!Number(info[1])||Number(info[1])===localSession)throw Error('Invalid child marker')
  return '\\\\.\\pipe\\'+info[0]
}
async function getChildCaps(pipe){
 let caps=childCaps.get(pipe)
 if(caps)return caps
 caps=await send({mode:'child',op:'status'},pipe)
 if(!caps.error){
  childCaps.set(pipe,caps)
  if(childCaps.size>4)childCaps.delete(childCaps.keys().next().value)
 }
 return caps
}
function regionKey(q){
 return JSON.stringify([q.mode??'background',q.window,q.crops,q.backend??'auto',q.format??'png',q.quality??null])
}
function prepare(q){
 if(!q.crops)return q
 return {...q,op:'regions',previous:q.changed?regionCache.get(regionKey(q)):undefined}
}
async function run(q){
 check(q)
 const pipe=q.mode==='child'?await childPipe():undefined
 if(pipe&&(q.points||q.watch||q.expect)&&!(await getChildCaps(pipe)).childBatch)throw Error('Refresh the child worker for checked input')
 try{return format(q,await send(prepare(q),pipe))}
 catch(e){if(pipe)childCaps.delete(pipe);throw e}
}
function format(q,result){
 if(result.error)return result
 if(q.crops&&q.changed){
  regionCache.set(regionKey(q),result.images.map(image=>image.digest))
  for(const image of result.images)delete image.digest
  if(regionCache.size>20)regionCache.delete(regionCache.keys().next().value)
 }
 if(result.tree&&q.op==='inspect'){
  const key=JSON.stringify({...q,changed:undefined})
  const old=cache.get(key)
  const current=new Map(result.tree.controls.map(c=>[c.id,JSON.stringify(c)]))
  cache.set(key,current)
  if(cache.size>20)cache.delete(cache.keys().next().value)
  if(q.changed&&old){
   result.tree.controls=result.tree.controls.filter(c=>old.get(c.id)!==current.get(c.id))
   result.tree.missing=[...old.keys()].filter(k=>!current.has(k))
   result.tree.delta=true
  }
 }
 if(result.image&&q.ocr&&result.ocr===undefined){
  const t=spawnSync(join(process.env.ProgramFiles,'Tesseract-OCR','tesseract.exe'),['stdin','stdout'],{input:Buffer.from(result.image.base64,'base64'),windowsHide:true,timeout:15000})
  result.ocr=t.status===0?t.stdout.toString('utf8').trim().slice(0,5000):'OCR unavailable'
  result.ocrBackend=t.status===0?'tesseract':'unavailable'
 }
 return result
}
async function batch(steps){
 if(!Array.isArray(steps)||!steps.length||steps.length>8)throw Error('Expected 1-8 steps')
 for(const q of steps){check(q);if(q.mode==='physical'||q.mode==='virtual'||q.op==='photoshopSelect')throw Error('Use individual requests for physical, virtual and Photoshop actions')}
 if(steps.length>1&&steps.every(q=>(q.mode??'background')==='background'&&['set','click','inspect','invoke','toggle','select','scroll','status','overlay'].includes(q.op))){
  const reply=await send({steps})
  if(reply.error)return [reply]
  return reply.rows.map((r,i)=>format(steps[i],r))
 }
 if(steps.length>1&&steps.every(q=>q.mode==='child'&&q.window===steps[0].window&&q.op!=='launch')){
  const pipe=await childPipe()
  if((await getChildCaps(pipe)).childBatch){
   let reply
   try{reply=await send({mode:'child',steps:steps.map(prepare)},pipe)}
   catch(e){childCaps.delete(pipe);throw e}
   if(reply.error)return [reply]
   return reply.rows.map((row,i)=>format(steps[i],row))
  }
 }
 const results=[]
 for(const q of steps){
  try{results.push(await run(q))}catch(e){results.push({error:e.message})}
  if(results.at(-1).error||results.at(-1).warning||q.mode==='child'&&results.at(-1).focusChanged)break
 }
 return results
}
async function rpc(m){
 const response={jsonrpc:'2.0',id:m.id}
 if(m.method==='initialize')response.result={protocolVersion:['2024-11-05','2025-03-26','2025-06-18','2025-11-25'].includes(m.params.protocolVersion)?m.params.protocolVersion:'2025-06-18',capabilities:{tools:{}},serverInfo:{name:'qi-mini-desktop',version:'0.10.0'}}
 else if(m.method==='tools/list')response.result={tools}
 else if(m.method==='ping')response.result={}
 else if(m.method==='tools/call'){
  const content=[]
  try{
   const {name,arguments:args}=m.params
   if(!tools.some(t=>t.name===name))throw Error('Unknown tool')
   const rows=name==='qi_batch'?await batch(args.steps):[await run(args)]
   for(const r of rows){
    for(const image of r.images??(r.image?[r.image]:[])){
     if(image.base64){content.push({type:'image',mimeType:image.mimeType??'image/png',data:image.base64});delete image.base64}
    }
    content.push({type:'text',text:JSON.stringify(r)})
   }
   response.result={content,isError:rows.some(r=>!!r.error)}
  }catch(e){response.result={isError:true,content:[{type:'text',text:e.message}]}}
 }else response.error={code:-32601,message:'Method not found'}
 return response
}
const [cmd,...args]=process.argv.slice(2)
try{
 if(cmd==='mcp'){
  for await(const line of createInterface({input:process.stdin})){
   try{const m=JSON.parse(line);if(m.id!==undefined)console.log(JSON.stringify(await rpc(m)))}
   catch{console.log(JSON.stringify({jsonrpc:'2.0',id:null,error:{code:-32700,message:'Invalid request'}}))}
  }
 }else if(cmd==='setup'){
  const p=spawnSync(ps,['-NoProfile','-STA','-File',join(root,'src','Setup.ps1')],{stdio:'inherit'})
  if(p.error)throw p.error
  process.exitCode=p.status??1
 }else if(cmd==='open'){
  const pass=[]
  for(let i=0;i<args.length;i++){
   if((args[i]==='--width'||args[i]==='--height')&&i+1<args.length&&/^\d+$/.test(args[i+1])){pass.push(args[i],args[++i])}
   else if(args[i]==='--test'){pass.push(args[i])}
   else throw Error('Unknown open option '+args[i])
  }
  const p=spawn(join(root,'bin','QiMini.exe'),pass,{detached:true,stdio:'ignore'})
  p.unref()
 }else if(!cmd||cmd==='--help'){
  console.log('Qi Mini Desktop 0.10.0 | setup | open [--width W --height H] | mcp | json (stdin) | '+operations.join(' ')+'\n--mode background|virtual|child|physical --window TOKEN --id ID --at X,Y --format png|jpeg --out NEW.png')
 }else{
  let q={op:cmd},out
  if(cmd==='json')q=JSON.parse(readFileSync(0,'utf8'))
  else while(args.length){
   const option=args.shift()
   if(!option.startsWith('--'))throw Error('Expected --option')
   const k=option.slice(2),f=fields[k]
   if(k==='out'){out=args.shift();continue}
   if(!f)throw Error('Unknown option '+option)
   const v=f.type==='boolean'?true:args.shift()
   if(v===undefined)throw Error('Missing '+k)
   q[k]=f.type==='array'?(f.items.type==='object'?JSON.parse(v):f.items.type==='string'?v.split(','):v.split(',').map(Number)):f.type==='integer'?Number(v):v
  }
  if(out&&q.crops)throw Error('Use JSON output for crops')
  const result=Array.isArray(q)?await batch(q):await run(q)
  if(out&&result.image){writeFileSync(out,Buffer.from(result.image.base64,'base64'),{flag:'wx'});delete result.image.base64;result.file=out}
  console.log(JSON.stringify(result))
  if([result].flat().some(r=>r.error))process.exitCode=1
 }
}catch(e){console.error(JSON.stringify({error:e.message}));process.exitCode=1}
finally{worker?.stdin.end();pipeConn?.destroy()}
