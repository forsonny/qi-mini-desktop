import {spawn} from 'node:child_process'
import assert from 'node:assert/strict'
import {createInterface} from 'node:readline'
import {fileURLToPath} from 'node:url'
const root=fileURLToPath(new URL('../',import.meta.url))
const mode=process.argv.includes('--child')?'child':'background'
const client=spawn(process.execPath,['qi.mjs','mcp'],{cwd:root,stdio:['pipe','pipe','inherit']})
const lines=createInterface({input:client.stdout})[Symbol.asyncIterator]()
let id=0
async function call(method,params){
 client.stdin.write(JSON.stringify({jsonrpc:'2.0',method,id:++id,params})+'\n')
 const response=JSON.parse((await lines.next()).value)
 assert.equal(response.id,id)
 assert(!response.error)
 return response.result
}
async function send(op,args={},fail=false){
 const res=await call('tools/call',{name:'qi_desktop',arguments:{op,mode,...args}})
 assert(!res.isError||fail,res.content.at(-1).text.slice(0,160))
 const data=JSON.parse(res.content.at(-1).text)
 assert.equal(res.isError,fail,JSON.stringify(data).slice(0,300))
 if(op==='capture'&&!fail)assert(res.content[0].data.startsWith(args.format==='jpeg'?'/9j/':'iVBOR'))
 return data
}
try{
 assert.equal((await call('initialize',{protocolVersion:'2025-06-18',capabilities:{},clientInfo:{name:'test',version:'1'}})).serverInfo.name,'qi-mini-desktop')
 assert.equal((await call('tools/list',{})).tools.length,2)
 const status=await send('status')
 console.log(status)
 if(mode==='child' && !process.argv.includes('--reuse')){
  assert.notEqual(status.session,(await send('status',{mode:'background'})).session)
  await send('launch',{exe:root+'bin\\Fixture.exe'})
  await new Promise(r=>setTimeout(r,1200))
 }
 const targets=(await send('windows',{find:'QiMiniFixture'})).windows.filter(w=>w.app==='Fixture')
 assert.equal(targets.length,1)
 const window=targets[0].window
 const opts={window,values:true,interactive:true}
 const initial=await send('inspect',opts)
 const edit=initial.tree.controls.find(c=>c.actions.includes('Value'))
 const btn=initial.tree.controls.find(c=>c.name.startsWith('Count'))
 assert(edit&&btn)
 await send('inspect',{window:'0-1-1-1'},true)
 await send('click',{window,id:'1_111111'},true)
 if(mode==='background'){
  await send('click',{window,at:[40,120]},true)
  await send('key',{window,key:'Enter'},true)
 }
 const sample='Probe '+Date.now()
 const result=await send('set',{window,id:edit.id,text:sample})
 assert(result.verified&&!result.focusChanged)
 const regions={op:'capture',mode,window,crops:[...btn.rect,12,60,4,4],changed:true}
 const capture=args=>call('tools/call',{name:'qi_desktop',arguments:{op:'capture',mode,window,...args}})
 const first=await capture(regions)
 assert(!first.isError&&first.content.length===3,first.content.at(-1).text)
 for(const [i,crop] of [btn.rect,[12,60,4,4]].entries()){
  assert.equal(first.content[i].data,(await capture({crop})).content[0].data)
 }
 const same=await call('tools/call',{name:'qi_batch',arguments:{steps:[regions,{...regions,backend:'auto'}]}})
 assert(!same.isError&&same.content.length===2)
 for(const row of same.content)assert(JSON.parse(row.text).images.every(i=>i.unchanged))
 for(const bad of [{crops:[1,2]},{crops:[0,0,1,1,2,3,0,8]},{crops:[0,0,9999,9999]},{...regions,ocr:true},{...regions,crop:btn.rect}]){
  assert((await capture(bad)).isError)
 }
 const click=await send('click',{window,id:btn.id})
 assert(!click.focusChanged)
 const delta=await send('inspect',{...opts,changed:true})
 assert(delta.tree.delta)
 assert(delta.tree.controls.some(c=>c.value===sample))
 assert(delta.tree.controls.some(c=>c.name.startsWith('Count')&&c.name!==btn.name))
 const update=await capture(regions)
 assert.equal(update.content.length,2)
 assert.deepEqual(JSON.parse(update.content[1].text).images.map(i=>i.unchanged),[false,true])
 assert.notEqual(update.content[0].data,first.content[0].data)
 assert.equal(update.content[0].data,(await capture({crop:btn.rect})).content[0].data)
 console.log('PASS same-frame crops, byte parity, change detection and invalid requests')
 const shot=await send('capture',{window,annotate:true,crop:[0,0,320,170]})
 assert.equal(shot.image.width,320)
 assert.equal(shot.captureBackend,'window')
 const plain={window,crop:btn.rect}
 const reference=await capture({...plain,backend:'window'})
 assert.equal(JSON.parse(reference.content[1].text).captureBackend,'window')
 const automatic=await capture({...plain,backend:'auto'})
 assert(['window','gpu'].includes(JSON.parse(automatic.content[1].text).captureBackend))
 assert.equal(automatic.content[0].data,reference.content[0].data)
 assert((await capture({...plain,backend:'invalid'})).isError)
 const protect=initial.tree.controls.find(c=>c.name==='Protect')
 assert(protect)
 await send('click',{window,id:protect.id})
 try{
  for(const args of [plain,regions]){
   const blocked=await capture(args)
   assert(blocked.isError&&blocked.content.length===1&&blocked.content[0].text.includes('Password field present'))
  }
 }finally{await send('click',{window,id:protect.id})}
 assert(!(await capture(plain)).isError)
 // Verify JPEG capture, quality guards, WinRT OCR with bounding boxes, and warm GPU static capture
 const jpegRes=await capture({...plain,format:'jpeg',quality:80})
 assert(!jpegRes.isError&&jpegRes.content[0].mimeType==='image/jpeg'&&jpegRes.content[0].data.startsWith('/9j/'))
 assert((await capture({...plain,quality:80})).isError)
 assert((await capture({...plain,format:'jpeg',quality:101})).isError)
 const jpegCrops=await capture({crops:[...btn.rect,12,60,4,4],format:'jpeg',quality:75})
 assert(!jpegCrops.isError&&jpegCrops.content[0].mimeType==='image/jpeg'&&jpegCrops.content[1].mimeType==='image/jpeg')
 const ocrShot=await send('capture',{window,ocr:true})
 assert.equal(ocrShot.ocrBackend,'winrt')
 assert(/DESKTOP|MINI|Count/i.test(ocrShot.ocr),'Unexpected OCR: '+ocrShot.ocr)
 assert(Array.isArray(ocrShot.ocrWords)&&ocrShot.ocrWords.length>0)
 for(const w of ocrShot.ocrWords){assert(typeof w.text==='string'&&Array.isArray(w.rect)&&w.rect.length===4)}
 // Warm up GPU capture and verify static-window capture stays on GPU
 await capture(plain)
 await new Promise(r=>setTimeout(r,200))
 const warmGpu=await capture(plain)
 assert(!warmGpu.isError&&JSON.parse(warmGpu.content[1].text).captureBackend==='gpu','Expected warm GPU capture, got '+warmGpu.content[1].text)
 // Verify click-through visual overlay guidance (non-activating, clearable, and blocks protected windows)
 const ovShown=await send('overlay',{window,note:'Qi guidance smoke check',ttlMs:1200,items:[{id:btn.id,label:'Counter',color:'orange',style:'box'},{rect:[24,195,120,32],label:'Target',color:'blue',style:'arrow'}]})
 assert(ovShown.shown&&ovShown.count===2)
 const ovCleared=await send('overlay',{clear:true})
 assert(ovCleared.cleared)
 assert((await call('tools/call',{name:'qi_desktop',arguments:{op:'overlay',mode:'virtual',note:'bad'}})).isError)
 assert((await call('tools/call',{name:'qi_desktop',arguments:{op:'overlay',items:[{id:btn.id}]}})).isError)
 await send('click',{window,id:protect.id})
 try{await send('overlay',{window,note:'blocked'},true)}
 finally{await send('click',{window,id:protect.id})}
 assert((await call('tools/call',{name:'qi_desktop',arguments:{op:'tile',windows:[window]}})).isError)
 assert((await call('tools/call',{name:'qi_desktop',arguments:{op:'tile',mode:'virtual',windows:[window,window]}})).isError)
 console.log('PASS capture backend, JPEG, WinRT OCR boxes, warm GPU, overlays, tile guards and live password checks')
 const group=await call('tools/call',{name:'qi_batch',arguments:{steps:[{op:'inspect',mode,window,find:'Count'},{op:'status',mode}]}})
 assert(!group.isError&&group.content.length===2)
 if(mode==='background'){
  const steps=[{op:'set',window,id:edit.id,text:sample},{op:'click',window,id:btn.id},{op:'inspect',...opts}]
  const batch=steps=>call('tools/call',{name:'qi_batch',arguments:{steps}})
  const times={separate:[],batch:[]}
  let count=Number(delta.tree.controls.find(c=>c.id===btn.id).name.split(' ')[1])
  for(let i=0;i<12;i++){
   steps[0].text='Timing '+i
   const start=performance.now()
   let rows
   if(i%2){
    const response=await batch(steps)
    assert(!response.isError)
    rows=response.content.map(r=>JSON.parse(r.text))
   }else rows=[await send('set',steps[0]),await send('click',steps[1]),await send('inspect',opts)]
   times[i%2?'batch':'separate'].push(Math.round(performance.now()-start))
   assert(rows[0].verified&&!rows[0].focusChanged&&!rows[1].focusChanged&&!rows[2].focused)
   assert(rows[2].tree.controls.some(c=>c.id===edit.id&&c.value===steps[0].text))
   count++
   assert.equal(rows[1].observedName,"Count "+count)
   assert.equal(rows[1].verified,false)
   assert(rows[2].tree.controls.some(c=>c.id===btn.id&&c.name==='Count '+count))
  }
  console.log('Warm MCP milliseconds',times)
  const failed=await batch([{op:'click',window,id:'1_111111'},steps[1]])
  assert(failed.isError&&failed.content.length===1)
  const compound=await batch([{op:'set',window,find:edit.automationId,text:'Compound'},
   {op:'click',window,find:'Count '+count,expect:'Count '+(count+1)},steps[2]])
  assert(!compound.isError,compound.content.at(-1).text)
  const [field,button,after]=compound.content.map(r=>JSON.parse(r.text))
  assert.equal(button.observedName,"Count "+(count+1))
  assert(field.verified&&button.verified&&!field.focusChanged&&!button.focusChanged)
  assert(after.tree.controls.some(c=>c.value==='Compound'))
  assert(after.tree.controls.some(c=>c.name==='Count '+(count+1)))
  await send('click',{window,find:'Count'},true)
  const delayed=initial.tree.controls.filter(c=>c.name==='Delayed').sort((a,b)=>a.rect[1]-b.rect[1])
  assert.equal(delayed.length,2)
  await send('click',{window,find:'Delayed'},true)
  const waited=await send('click',{window,id:delayed[0].id,expect:'Ready'})
  assert(waited.verified&&!waited.focusChanged)
  await send('click',{window,id:delayed[1].id},true)
  const mixed=await batch([{op:'inspect',...opts,changed:true},{op:'status'}])
  assert(!mixed.isError&&JSON.parse(mixed.content[0].text).tree.delta)
  const forbidden=await batch([{op:'click',window,id:btn.id},{op:'status',mode:'physical'}])
  assert(forbidden.isError)
  assert((await batch([{op:'click',window,find:'Ready',at:[1,1]}])).isError)
  const wrong=await batch([{...steps[1],expect:'Not the result'},steps[1]])
  assert.equal(wrong.content.length,1)
  const unverified=JSON.parse(wrong.content[0].text)
  assert(!unverified.verified&&unverified.warning)
  assert.equal(unverified.observedName,"Count "+(count+2))
  assert((await send('inspect',opts)).tree.controls.some(c=>c.name==='Count '+(count+2)))
  const pointer={window,mode:'virtual',at:[btn.rect[0]+20,btn.rect[1]+12]}
  const moved=await send('move',pointer)
  assert(moved.method==='PostMessage'&&!moved.focusChanged&&moved.verified===false)
  await send('click',{...pointer,at:[-1,0]},true)
  await send('drag',{...pointer,to:[edit.rect[0]+10,edit.rect[1]+10]},true)
  await send('photoshopSelect',{window,document:'D:\\TEMP\\sample.bmp',rect:[0,0,5,5]},true)
  for(const bad of [{...pointer,op:'click',id:btn.id},{...pointer,op:'drag'},{...pointer,op:'key',key:'Enter'}]){
   assert((await call('tools/call',{name:'qi_desktop',arguments:bad})).isError)
  }
  assert((await batch([{...pointer,op:'click'},{op:'status'}])).isError)
  assert((await send('inspect',opts)).tree.controls.some(c=>c.name==='Count '+(count+2)))
  const label=(await send('inspect',{window,find:'QI MINI DESKTOP'})).tree.controls[0]
  const [x,y]=label.rect
  const at=[x+12,y+12]
  for(const op of ['click','drag']){
   const result=await send(op,{window,mode:'virtual',at,...(op==='drag'?{to:[x+52,y+22]}:{})})
   assert(result.sent===op&&!result.focusChanged&&!result.verified)
   const effect=await send('inspect',{window,find:'12,12 to'})
   assert.equal(effect.tree.controls[0]?.name,op==='click'?'Click 12,12 to 12,12':'Drag 12,12 to 52,22')
  }
  console.log('PASS virtual move, click, drag, bounds, cross-control drag, mode, batch and Photoshop target guards')
 }
 if(mode==='child'){
  await send('focus',{window})
  await send('click',{window,at:[btn.rect[0]+25,btn.rect[1]+15]})
  const next=await send('inspect',opts)
  assert(next.tree.controls.some(c=>c.name==='Count '+(Number(btn.name.split(' ')[1]||0)+2)))
  await send('click',{window,at:[edit.rect[0]+10,edit.rect[1]+8]})
  await send('hotkey',{window,key:'ctrl+a'})
  await send('type',{window,text:'Independent'})
  assert((await send('inspect',opts)).tree.controls.some(c=>c.value==='Independent'))
  const counter=Number(btn.name.split(' ')[1]||0)+2
  const point={op:'click',mode,window,at:[btn.rect[0]+25,btn.rect[1]+15]}
  const batch=steps=>call('tools/call',{name:'qi_batch',arguments:{steps}})
  const checked=await batch([{...point,expect:'Count '+(counter+1)},{...point,watch:btn.rect}])
  assert(!checked.isError&&checked.content.length===2,JSON.stringify(checked))
  assert(JSON.parse(checked.content[0].text).verified)
  const changed=JSON.parse(checked.content[1].text)
  assert(changed.regionChanged&&!changed.verified)
  const missed=await batch([{...point,expect:'Missing'},point])
  assert(missed.content.length===1&&JSON.parse(missed.content[0].text).warning)
  assert.equal(JSON.parse(missed.content[0].text).recovery.window,window)
  const unchanged=await batch([{...point,watch:[12,60,4,4]},point])
  assert(unchanged.content.length===1&&JSON.parse(unchanged.content[0].text).regionChanged===false)
  await send('click',{...point,watch:[-1,0,10,10]},true)
  assert((await send('inspect',opts)).tree.controls.some(c=>c.name==='Count '+(counter+4)))
  const label=(await send('inspect',{window,find:'QI MINI DESKTOP'})).tree.controls[0]
  const [x,y]=label.rect
  const drag={window,at:[x+12,y+12],to:[x+52,y+22]}
  await send('drag',{...drag,points:[-1,0]},true)
  await send('drag',{...drag,points:[x+24,y+16,x+40,y+14]})
  assert((await send('inspect',{window,find:'Drag 12,12 to 52,22'})).tree.controls.length===1)
  console.log('PASS child expected name, visual change, batch stops and continuous path')
  if(process.argv.includes('--stress')){
   const start=performance.now()
   for(let i=0;i<1000;i+=8){
    const steps=Array.from({length:8},(_,j)=>({...point,expect:'Count '+(counter+5+i+j)}))
    const result=await batch(steps)
    assert(!result.isError&&result.content.length===8,result.content.at(-1).text)
    result.content.forEach(({text},j)=>{
     const row=JSON.parse(text)
     assert(row.verified&&!row.warning&&!row.focusChanged&&row.observedName===steps[j].expect,text)
    })
   }
   const last=await send('inspect',opts)
   assert(last.tree.controls.some(c=>c.name==='Count '+(counter+1004)))
   console.log('PASS 1000 consecutive verified clicks in ms',Math.round(performance.now()-start))
  }
 }
 console.log('PASS',mode,'MCP, targeting, rejection, field, clicks, delta, PNG and batch')
}finally{client.stdin.end()}
