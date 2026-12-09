import assert from 'node:assert/strict';
import fs from 'node:fs';
import vm from 'node:vm';
class Element{
 constructor(){this.children=[];this.events={};this.value='';this.checked=false;this.hidden=false;this.disabled=false;this.dataset={};this.textContent='';}
 append(...children){this.children.push(...children);}replaceChildren(...children){this.children=children;}
 addEventListener(name,fn){this.events[name]=fn;}querySelectorAll(){return [];}
}
async function scenario(eligible){
 const map=new Map(),get=id=>{if(!map.has(id))map.set(id,new Element());return map.get(id);};
 let fail=false,saveFailure=false;const calls=[];
 const connection={revision:'r1',integrationName:'infinity_urban',publicOrigin:'https://app.urbaninfinity.com.br',enabled:true,configured:true,registrationEligible:eligible,registration:'not_registered',callbacks:{sync_url:'https://app.urbaninfinity.com.br/api/pricelabs-pms/callbacks/sync',calendar_trigger_url:'https://app.urbaninfinity.com.br/api/pricelabs-pms/callbacks/calendar',hook_url:'https://app.urbaninfinity.com.br/api/pricelabs-pms/callbacks/hook'}};
 const context={document:{getElementById:get},window:{addEventListener(){}},Intl,Date,console,updateTimestamp(){},getLocale:()=> 'pt-BR',translate:s=>s,initShell:async()=>({canManage:true}),node:(tag,cls,text)=>Object.assign(new Element(),{tag,textContent:text}),requestJson:async(path,input)=>{
  calls.push({path,input});
  if(path==='/api/pricelabs-pms/admin'){if(fail)throw Error('READ FAILED');return{connection:{...connection},receipts:[]};}
  if(path.endsWith('/connection')){if(saveFailure)throw Error('SAVE FAILED');return{...connection};}
  if(path.endsWith('/remote'))return{revision:'remote-r1',syncUrl:null,calendarTriggerUrl:null,hookUrl:null,features:null};
  if(path.endsWith('/register'))return{confirmed:true,remote:{revision:'r2',syncUrl:connection.callbacks.sync_url,calendarTriggerUrl:connection.callbacks.calendar_trigger_url,hookUrl:connection.callbacks.hook_url,features:{min_stay:false}}};
  throw Error(path);
 }};
 const source=fs.readFileSync('src/InfinityUrban.Web/wwwroot/pricelabs-pms.js','utf8').replace(/^import.+\r?\n/gm,'');
 await vm.runInNewContext('(async()=>{'+source+'})()',context);
 assert.equal(get('pms-content').hidden,false);assert.equal(calls.length,1,'Opening setup must not call the real API automatically');
 assert.equal(get('pms-register').disabled,true);assert.equal(get('pms-token').value,'');
 get('pms-token').value='LOCAL FAKE TOKEN';await get('pms-connection-form').events.submit({preventDefault(){}});
 assert.equal(get('pms-token').value,'','Token must be cleared after saving');assert.match(get('pms-message').textContent,/Nenhuma configura/);
 await get('pms-inspect').events.click();assert.equal(get('pms-remote').hidden,false);
 get('pms-confirm-register').checked=true;get('pms-confirm-register').events.change();
 assert.equal(get('pms-register').disabled,!eligible,'Local demos must not offer remote registration');
 if(eligible){await get('pms-register-form').events.submit({preventDefault(){}});const registration=calls.find(c=>c.path.endsWith('/register'));assert.equal(registration.input.remoteRevision,'remote-r1');assert.equal(registration.input.confirm,true);assert.match(get('pms-message').textContent,/Nenhum pre/);}
 get('pms-origin').value='https://infinityboard.urbaninfinity.com.br';get('pms-origin').events.change();assert.equal(get('pms-inspect').disabled,true,'Unsaved connection settings must block remote actions');assert.equal(get('pms-register').disabled,true);
 get('pms-token').value='ANOTHER LOCAL FAKE TOKEN';saveFailure=true;
 await get('pms-connection-form').events.submit({preventDefault(){}});assert.equal(get('pms-token').value,'','Token must be cleared after a failed save');assert.equal(get('pms-remote').hidden,true);
 fail=true;await get('refresh').events.click();assert.equal(get('pms-content').hidden,true);assert.equal(get('pms-register').disabled,true);
}
await scenario(false);await scenario(true);
const source=fs.readFileSync('src/InfinityUrban.Web/wwwroot/pricelabs-pms.js','utf8');assert.doesNotMatch(source,/innerHTML|localStorage|sessionStorage/);
const shell=fs.readFileSync('src/InfinityUrban.Web/wwwroot/shell.js','utf8');assert.match(shell,/\['\/gestao','\/designacoes','\/integracao-pricelabs'\]\.includes\(path\)/);
console.log('PASS PMS admin UI: explicit API actions, cleared token fields, guarded HTTPS registration, remote revision confirmation, stale-data removal and restricted navigation.');
