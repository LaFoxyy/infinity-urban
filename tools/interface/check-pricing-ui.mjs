import assert from 'node:assert/strict';
import fs from 'node:fs';
import vm from 'node:vm';
import {english} from '../../src/InfinityUrban.Web/wwwroot/translations.js';

class Element{
  constructor(){this.children=[];this.events={};this.dataset={};this.value='';this.hidden=false;this.disabled=false;this.textContent='';this.checked=false;}
  append(...children){this.children.push(...children);}replaceChildren(...children){this.children=children;}
  addEventListener(name,fn){this.events[name]=fn;}querySelectorAll(){return [];}setAttribute(){}
}
async function scenario(canManage){
  const elements=new Map(),get=id=>{if(!elements.has(id))elements.set(id,new Element());return elements.get(id);};
  let saved={revision:'initial',links:[],onboarding:[],airbnbMarkup:10,bookingMarkup:20,history:[]},failWorkspace=false,failListings=false;
  const calls=[];
  const copy=value=>JSON.parse(JSON.stringify(value));
  const remoteListings=[{id:'existing',pms:'airbnb',name:'<img onerror=alert(1)>',currency:'BRL',base:200,min:100,max:500}];
  const context={
    document:{getElementById:get},window:{addEventListener(){}},location:{search:'?room=room-1'},URLSearchParams,Intl,Date,console,
    Option:class extends Element{constructor(text,value){super();this.textContent=text;this.value=value;}},
    node:(tag,className,text)=>Object.assign(new Element(),{tag,className,textContent:text}),updateTimestamp(){},getLocale:()=> 'pt-BR',translate:value=>value,confirm:()=>true,
    initShell:async()=>({canManage}),requestJson:async(path,body)=>{
      calls.push({path,body:copy(body??null)});
      if(path==='/api/pricing'){
        if(failWorkspace)throw new Error('WORKSPACE FAILED');
        return{configured:true,state:copy(saved),catalog:{properties:[{id:'building-1',title:'Prédio'}],rooms:[{id:'room-1',propertyId:'building-1',title:'Apartamento'}]}};
      }
      if(path==='/api/pricing/listings'){if(failListings)throw new Error('LISTINGS FAILED');return remoteListings;}
      if(path.endsWith('/rates'))return[{id:'rate-1',title:'Tarifa',supported:true}];
      if(path==='/api/pricing/links'){
        saved={...saved,revision:'linked',links:[{roomId:'room-1',ratePlanId:'rate-1',listingId:body.listingId,pms:body.pms}]};return copy(saved);
      }
      if(path==='/api/pricing/preview')return{currency:'BRL',refreshedAt:null,warnings:['Prévia de validação'],days:[{date:'2027-01-01',source:100.05,airbnb:110.06,booking:120.06,minStay:2,checkIn:true,checkOut:false,extraPersonFee:50}]};
      if(path.endsWith('/rules')){saved.links[0].draftRules=body.rules;return copy(saved);}
      throw new Error('Unexpected request '+path);
    }
  };
  const source=fs.readFileSync('src/InfinityUrban.Web/wwwroot/pricing.js','utf8').replace(/^import.+\r?\n/gm,'');
  await vm.runInNewContext('(async()=>{'+source+'})()',context);
  assert.equal(get('pricing-content').hidden,false);assert.equal(get('pricing-airbnb').value,10);assert.equal(get('pricing-booking').value,20);
  assert.equal(calls.some(c=>c.path==='/api/pricing/listings'),false,'Page opening must not trigger billable PriceLabs queries');
  await get('load-pricelabs').events.click();assert.equal(get('pricing-listing').children[1].textContent,'<img onerror=alert(1)> · airbnb · existing');
  get('pricing-listing').value='0';get('pricing-listing').events.change();get('pricing-rate').value='rate-1';get('pricing-rate').events.change();get('pricing-confirm').checked=true;
  assert.equal(get('pricing-link-save').disabled,!canManage,'Staff must not be offered configuration writes');
  if(!canManage)return;
  await get('pricing-link-form').events.submit({preventDefault(){}});
  const write=calls.find(c=>c.path==='/api/pricing/links');assert.equal(write.body.pms,'airbnb');assert.equal(write.body.listingId,'existing');assert.equal(write.body.confirm,true);
  assert.match(get('pricing-message').textContent,/rascunho/);
  get('pricing-from').value='2027-01-01';get('pricing-to').value='2027-01-01';
  await get('pricing-preview-form').events.submit({preventDefault(){}});
  assert.equal(get('pricing-preview').hidden,false);assert.equal(get('pricing-preview-rows').children.length,1);
  const cells=get('pricing-preview-rows').children[0].children;
  assert.match(cells[2].textContent,/110,06/);assert.equal(cells[6].textContent,'Restrita');assert.equal(cells[7].textContent,'Requer conferência');
  get('pricing-from').events.change();assert.equal(get('pricing-preview').hidden,true,'Changing the query must discard stale results');
  get('pricing-min').value='100';get('pricing-base').value='200';get('pricing-max').value='';get('pricing-min-stay').value='';
  await get('pricing-rules-form').events.submit({preventDefault(){}});
  assert.equal(calls.find(c=>c.path.endsWith('/rules')).body.rules.max,null,'An empty maximum stays unset');
  failListings=true;await get('load-pricelabs').events.click();assert.equal(get('pricing-link-save').disabled,true);assert.equal(get('pricing-listings-error').hidden,false);
  failWorkspace=true;await get('refresh').events.click();assert.equal(get('pricing-content').hidden,true);assert.equal(get('pricing-link-save').disabled,true);assert.equal(get('pricing-error').hidden,false,'Failed refresh must not leave editable stale state');
}
await scenario(true);await scenario(false);

const html=fs.readFileSync('src/InfinityUrban.Web/Pages/pricing.html','utf8');
for(const [pt,en] of Object.entries(english)){if(pt==='Precificação'||pt==='Modo de validação')assert.ok(en);}
assert.match(html,/Nada nesta tela publica preços/);assert.doesNotMatch(html,/API.?Key|password|senha/i);
const script=fs.readFileSync('src/InfinityUrban.Web/wwwroot/pricing.js','utf8');assert.doesNotMatch(script,/innerHTML|localStorage/);
assert.equal(english['Regras comerciais em rascunho'],'Draft business rules');
console.log('PASS Pricing UI: explicit draft mode, no automatic PriceLabs queries, safe listing names, provider identity, permissions, precise previews, unset limits, stale-result invalidation and fail-closed refresh.');
