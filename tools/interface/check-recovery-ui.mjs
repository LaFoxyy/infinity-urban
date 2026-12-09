import fs from 'node:fs';import vm from 'node:vm';import assert from 'node:assert/strict';
import {recoveryLink} from '../../src/InfinityUrban.Web/wwwroot/recovery-link.js';
import {translate} from '../../src/InfinityUrban.Web/wwwroot/i18n.js';

assert.equal(recoveryLink({hash:'',search:''}),null);
assert.equal(recoveryLink({hash:'#type=signup&access_token=signup-token',search:''}),null);
assert.deepEqual(recoveryLink({hash:'#access_token=fake-token&type=recovery&refresh_token=discard-me',search:''}),{accessToken:'fake-token',tokenHash:null});
assert.deepEqual(recoveryLink({hash:'',search:'?token_hash=fake-hash&type=recovery'}),{accessToken:null,tokenHash:'fake-hash'});
assert.equal(recoveryLink({hash:'#error=access_denied&error_description=SECRET',search:''}).invalid,true);
assert.equal(recoveryLink({hash:'#type=recovery',search:''}).invalid,true);
assert.equal(recoveryLink({hash:'',search:'?token_hash=hash'}).invalid,true);
assert.equal(translate('Senha alterada com sucesso. Entre com sua nova senha.','en'),'Password changed successfully. Sign in with your new password.');

class Element{
 constructor(){this.events={};this.dataset={};this.hidden=false;this.value='';this.disabled=false;this.textContent='';this.type='password';}
 addEventListener(name,fn){this.events[name]=fn;}setAttribute(){}focus(){}querySelector(){return this.submit??=new Element();}
}
async function scenario(hash){
 const elements=new Map(),get=id=>{if(!elements.has(id))elements.set(id,new Element());return elements.get(id);};let fail=false;
 const requests=[],order=[];const location={hash,search:'',pathname:'/login',replace:path=>{throw Error('Unexpected redirect '+path);},reload(){}};
 const context={location,history:{replaceState(){order.push('clean-url');location.hash='';}},URLSearchParams,AbortSignal,console,TypeError,
   document:{getElementById:get,querySelectorAll:()=>[]},window:{addEventListener(){}},initLanguage(){},recoveryLink,
   fetch:async(path,options)=>{order.push('request');const body=options?.body?JSON.parse(options.body):null;requests.push({path,body});
    if(path==='/api/auth/form')return{ok:true,json:async()=>({csrfToken:'csrf'})};
    if(path==='/api/auth/session')return{ok:false,status:401};
    if(fail)return{ok:false,status:503,json:async()=>({error:'SMTP unavailable'})};
    return{ok:true,status:200,json:async()=>({canReset:true,message:'SUCCESS'})};
   }};
 const source=fs.readFileSync('src/InfinityUrban.Web/wwwroot/app.js','utf8').replace(/^import.+\r?\n/gm,'');
 await vm.runInNewContext('(async()=>{'+source.replace('initializeAuth().catch','await initializeAuth().catch')+'})()',context);
 if(hash){
  assert.equal(order[0],'clean-url');assert.equal(get('password-reset-form').hidden,false);assert.equal(get('tabs').hidden,true);
  assert.equal(requests.some(r=>r.path==='/api/auth/session'),false,'Recovery links must never automatically enter the portal');
  assert.equal(requests.find(r=>r.path==='/api/auth/recovery/session').body.accessToken,'fake-token');
  get('reset-password').value='new-fake-password';get('reset-confirm').value='different';
  await get('password-reset-form').events.submit({preventDefault(){},currentTarget:get('password-reset-form')});
  assert.equal(requests.some(r=>r.path.endsWith('/password')),false,'Mismatching passwords must not be sent');
  get('reset-password').value='new-fake-password';get('reset-confirm').value='new-fake-password';
  await get('password-reset-form').events.submit({preventDefault(){},currentTarget:get('password-reset-form')});
  assert.equal(get('panel-login').hidden,false);assert.equal(get('password-reset-form').hidden,true);assert.equal(get('reset-password').value,'');
  assert.equal(get('feedback').textContent,'SUCCESS');
 }else{
  get('forgot-password').events.click();get('recovery-email').value='  fake@example.com  ';
  await get('recovery-form').events.submit({preventDefault(){},currentTarget:get('recovery-form')});
  assert.deepEqual(requests.find(r=>r.path==='/api/auth/recovery').body,{email:'fake@example.com'});assert.equal(get('feedback').dataset.tone,'success');
  fail=true;await get('recovery-form').events.submit({preventDefault(){},currentTarget:get('recovery-form')});
  assert.equal(get('feedback').textContent,'SMTP unavailable');assert.equal(get('recovery-form').submit.disabled,false);
 }
}
await scenario('');await scenario('#access_token=fake-token&type=recovery&refresh_token=discard-me');
const app=fs.readFileSync('src/InfinityUrban.Web/wwwroot/app.js','utf8');assert.doesNotMatch(app,/contate a administra|localStorage|sessionStorage/);
console.log('PASS Password recovery UI: provider email request, implicit/hash links, immediate URL cleanup, no portal auto-login, password confirmation, error handling, cleared fields and English translations.');
