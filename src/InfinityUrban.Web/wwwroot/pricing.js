import{initShell,requestJson,node,updateTimestamp}from'./shell.js';
import{getLocale,translate}from'./i18n.js';

const $=id=>document.getElementById(id);
let member,workspace,listings=[],rates=[],selected='',busy=false,roomGeneration=0;
const error=(id,message='')=>{$(id).textContent=message;$(id).hidden=!message;};
const state=()=>workspace?.state;
const link=()=>state()?.links.find(l=>l.roomId===selected);
const listing=()=>{const i=$('pricing-listing').value;return i===''?null:listings[Number(i)];};
const message=text=>error('pricing-message',text);
const button=(label,action)=>{const b=node('button','outline-button',label);b.type='button';b.addEventListener('click',()=>run(action));return b;};
const invalidate=()=>{$('pricing-preview').hidden=true;$('pricing-preview-rows').replaceChildren();};
function permissions(){
  const admin=!!member?.canManage,available=!!workspace;
  for(const form of ['pricing-link-form','pricing-markup-form','pricing-rules-form'])for(const element of $(form).querySelectorAll('input,select,button'))element.disabled=busy||!admin||!available;
  $('pricing-room').disabled=busy||!available;
  $('pricing-link-save').disabled=busy||!admin||!available||!listing()||!rates.some(r=>r.supported&&r.id===$('pricing-rate').value);
  $('pricing-rules-save').disabled=busy||!admin||!link();
  $('pricing-request-create').disabled=busy||!admin||!available||!selected||!!link()||state()?.onboarding.some(o=>o.roomId===selected);
  $('pricing-restore').disabled=busy||!admin||!available||!$('pricing-snapshot').value;
  $('load-pricelabs').disabled=busy||!workspace?.configured;
  $('pricing-preview-button').disabled=busy||!link()||!workspace?.configured;
  $('refresh').disabled=busy;
}
async function run(action){if(busy)return;busy=true;error('pricing-error');message('');permissions();try{await action();}catch(e){invalidate();error('pricing-error',e.message);}finally{busy=false;permissions();}}
function renderRooms(){
  const q=$('pricing-search').value.trim().toLocaleLowerCase();const body=$('pricing-rooms');body.replaceChildren();
  for(const room of workspace.catalog.rooms){
    const parent=workspace.catalog.properties.find(p=>p.id===room.propertyId);
    if(q&&!`${room.title} ${parent?.title||''}`.toLocaleLowerCase().includes(q))continue;
    const associated=state().links.find(l=>l.roomId===room.id),waiting=state().onboarding.some(o=>o.roomId===room.id);
    const source=listings.find(l=>l.id===associated?.listingId&&l.pms===associated?.pms);
    const tr=node('tr');const identity=node('td',null,source?.name||associated?.listingId||'—',true);
    if(associated)identity.append(node('small',null,associated.pms,true));
    const actions=node('td');actions.append(button('Selecionar',()=>choose(room.id)));
    if(member.canManage&&(associated||waiting))actions.append(button('Remover rascunho',async()=>{
      if(!confirm(translate('Remover somente este rascunho local?')))return;
      workspace.state=await requestJson(`/api/pricing/rooms/${room.id}/unlink`,{revision:state().revision});invalidate();renderRooms();renderHistory();await choose(selected);
    }));
    tr.append(node('td',null,room.title,true),node('td',null,parent?.title||'—',true),identity,node('td',null,associated?'Vínculo em validação':waiting?'Criação pendente de integração':'Sem vínculo'),actions);body.append(tr);
  }
  if(!body.children.length){const tr=node('tr'),td=node('td',null,'Nenhum apartamento encontrado.');td.colSpan=5;tr.append(td);body.append(tr);}
}
function renderHistory(){
  $('pricing-airbnb').value=state().airbnbMarkup;$('pricing-booking').value=state().bookingMarkup;
  const actions={link:'Vínculo',rules:'Regras',markups:'Margens',unlink:'Remoção',restore:'Restauração','onboarding-request':'Solicitação de criação'};
  $('pricing-snapshot').replaceChildren(new Option(translate('Selecione um ponto de retorno'),''),...state().history.slice().reverse().map(h=>new Option(`${new Intl.DateTimeFormat(getLocale(),{dateStyle:'short',timeStyle:'short'}).format(new Date(h.at))} · ${translate(actions[h.action]||h.action)}`,h.id)));
}
function showListing(){
  const item=listing();$('pricing-listing-info').textContent=item?`${item.name} · ${item.pms} · ${item.id} · ${item.currency}`:'';
  $('pricing-listing-info').dataset.i18nSkip='true';$('pricing-confirm').checked=false;permissions();
}
function selectLinkedListing(){
  const associated=link();const index=listings.findIndex(l=>l.id===associated?.listingId&&l.pms===associated?.pms);
  $('pricing-listing').value=index<0?'':String(index);showListing();
}
async function choose(roomId){
  selected=roomId;$('pricing-room').value=roomId;const generation=++roomGeneration;invalidate();rates=[];
  $('pricing-rate').replaceChildren(new Option(translate('Selecione uma tarifa'),''));selectLinkedListing();
  const draft=link()?.draftRules,source=listings.find(l=>l.id===link()?.listingId&&l.pms===link()?.pms);
  $('pricing-min').value=draft?.min??source?.min??'';$('pricing-base').value=draft?.base??source?.base??'';$('pricing-max').value=(draft?draft.max:source?.max)??'';$('pricing-min-stay').value=draft?.minStay??'';
  permissions();if(!roomId)return;
  try{
    const fetched=await requestJson(`/api/pricing/rooms/${encodeURIComponent(roomId)}/rates`);if(generation!==roomGeneration)return;
    rates=fetched;$('pricing-rate').replaceChildren(new Option(translate('Selecione uma tarifa'),''),...rates.map(r=>{const option=new Option(r.title,r.id);option.disabled=!r.supported;option.dataset.i18nSkip='true';return option;}));
    if(rates.some(r=>r.id===link()?.ratePlanId))$('pricing-rate').value=link().ratePlanId;
  }catch(e){if(generation===roomGeneration)error('pricing-error',e.message);}finally{permissions();}
}
async function reload(){
  invalidate();listings=[];rates=[];workspace=null;roomGeneration++;$('pricing-content').hidden=true;error('pricing-listings-error');
  workspace=await requestJson('/api/pricing');$('pricing-content').hidden=false;updateTimestamp(workspace.fetchedAt);
  $('pricing-connection').textContent=workspace.configured?'API disponível para consulta. Envio de alterações desativado.':'Aguardando habilitação da API. O login no PriceLabs não é suficiente.';
  $('pricing-listing').replaceChildren(new Option(translate('Consulte os anúncios primeiro'),''));
  $('pricing-room').replaceChildren(new Option(translate('Selecione um apartamento'),''),...workspace.catalog.rooms.map(r=>{const option=new Option(r.title,r.id);option.dataset.i18nSkip='true';return option;}));
  const query=new URLSearchParams(location.search).get('room');if(!selected&&query)selected=query;
  if(!workspace.catalog.rooms.some(r=>r.id===selected))selected='';
  renderRooms();renderHistory();await choose(selected);
}
$('refresh').addEventListener('click',()=>run(reload));
$('load-pricelabs').addEventListener('click',()=>run(async()=>{
  invalidate();listings=[];$('pricing-listing').replaceChildren(new Option(translate('Consulte os anúncios primeiro'),''));error('pricing-listings-error');
  try{listings=await requestJson('/api/pricing/listings');$('pricing-listing').replaceChildren(new Option(translate('Selecione um anúncio'),''),...listings.map((l,i)=>{const option=new Option(`${l.name} · ${l.pms} · ${l.id}`,String(i));option.dataset.i18nSkip='true';return option;}));renderRooms();await choose(selected);}
  catch(e){renderRooms();error('pricing-listings-error',e.message);}
}));
$('pricing-search').addEventListener('input',()=>{if(workspace)renderRooms();});
$('pricing-room').addEventListener('change',()=>run(()=>choose($('pricing-room').value)));
$('pricing-listing').addEventListener('change',showListing);$('pricing-rate').addEventListener('change',()=>{$('pricing-confirm').checked=false;permissions();});
$('pricing-snapshot').addEventListener('change',permissions);
$('pricing-link-form').addEventListener('submit',event=>{event.preventDefault();return run(async()=>{
  const item=listing();if(!item)throw new Error(translate('Selecione um anúncio'));
  workspace.state=await requestJson('/api/pricing/links',{revision:state().revision,roomId:selected,ratePlanId:$('pricing-rate').value,listingId:item.id,pms:item.pms,confirm:$('pricing-confirm').checked});
  invalidate();renderRooms();renderHistory();await choose(selected);message('Vínculo salvo em rascunho. Nenhuma conexão externa foi alterada.');
});});
$('pricing-request-create').addEventListener('click',()=>run(async()=>{
  workspace.state=await requestJson(`/api/pricing/rooms/${selected}/request-creation`,{revision:state().revision});renderRooms();renderHistory();invalidate();message('Solicitação registrada. A criação no PriceLabs aguarda a integração para PMS.');
}));
$('pricing-markup-form').addEventListener('submit',event=>{event.preventDefault();return run(async()=>{
  workspace.state=await requestJson('/api/pricing/markups',{revision:state().revision,airbnb:Number($('pricing-airbnb').value),booking:Number($('pricing-booking').value)});renderHistory();invalidate();message('Margens salvas em rascunho. Nenhum preço foi enviado.');
});});
$('pricing-rules-form').addEventListener('submit',event=>{event.preventDefault();return run(async()=>{
  workspace.state=await requestJson(`/api/pricing/rooms/${selected}/rules`,{revision:state().revision,rules:{base:Number($('pricing-base').value),min:Number($('pricing-min').value),max:$('pricing-max').value?Number($('pricing-max').value):null,minStay:$('pricing-min-stay').value?Number($('pricing-min-stay').value):null}});renderHistory();invalidate();message('Regras salvas em rascunho. As configurações do PriceLabs foram preservadas.');
});});
$('pricing-restore').addEventListener('click',()=>run(async()=>{
  if(!confirm(translate('Restaurar os rascunhos deste ponto? Nenhuma configuração externa será alterada.')))return;
  workspace.state=await requestJson('/api/pricing/restore',{revision:state().revision,snapshotId:$('pricing-snapshot').value});renderHistory();renderRooms();await choose(selected);message('Rascunhos locais restaurados.');
}));
function renderPreview(result){
  const money=value=>new Intl.NumberFormat(getLocale(),{style:'currency',currency:result.currency}).format(value);
  $('pricing-preview-warnings').replaceChildren(...result.warnings.map(w=>node('p',null,w)));
  $('pricing-preview-updated').textContent=result.refreshedAt?new Intl.DateTimeFormat(getLocale(),{dateStyle:'short',timeStyle:'short'}).format(new Date(result.refreshedAt)):translate('Atualização de origem não confirmada');
  const body=$('pricing-preview-rows');body.replaceChildren();
  for(const d of result.days){const tr=node('tr');const extra=d.weeklyDiscount!=null||d.monthlyDiscount!=null||d.extraPersonFee!=null?'Requer conferência':'—';
    for(const value of [new Intl.DateTimeFormat(getLocale(),{timeZone:'UTC'}).format(new Date(d.date+'T00:00:00Z')),money(d.source),money(d.airbnb),money(d.booking),d.minStay,d.checkIn==null?'Não informado':d.checkIn?'Permitida':'Restrita',d.checkOut==null?'Não informado':d.checkOut?'Permitida':'Restrita',extra])tr.append(node('td',null,value));body.append(tr);
  }
  $('pricing-preview').hidden=false;
}
$('pricing-preview-form').addEventListener('submit',event=>{event.preventDefault();return run(async()=>{
  invalidate();const result=await requestJson('/api/pricing/preview',{roomId:selected,from:$('pricing-from').value,to:$('pricing-to').value});renderPreview(result);
});});
for(const id of ['pricing-from','pricing-to'])$(id).addEventListener('change',invalidate);
window.addEventListener('urban-language-change',()=>{if(workspace){renderHistory();renderRooms();invalidate();}});
const today=new Intl.DateTimeFormat('en-CA',{timeZone:'America/Sao_Paulo',year:'numeric',month:'2-digit',day:'2-digit'}).format(new Date());
$('pricing-from').value=today;$('pricing-to').value=today;
try{member=await initShell();await run(reload);}catch(e){error('pricing-error',e.message);}
