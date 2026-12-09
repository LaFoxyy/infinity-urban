import{initShell,requestJson,node,updateTimestamp}from'./shell.js';
import{getLocale,translate}from'./i18n.js';
const $=id=>document.getElementById(id);
let view=null,remote=null,busy=false,dirty=false;
const error=text=>{$('pms-error').textContent=text;$('pms-error').hidden=!text;};
const message=text=>{$('pms-message').textContent=text;$('pms-message').hidden=!text;};
function controls(){
  for(const element of $('pms-connection-form').querySelectorAll('input,select,button'))element.disabled=busy||!view;
  $('pms-inspect').disabled=busy||dirty||!view?.connection.configured;
  $('pms-confirm-register').disabled=busy||dirty||!view?.connection.registrationEligible||!remote;
  $('pms-register').disabled=busy||dirty||!view?.connection.registrationEligible||!remote||!$('pms-confirm-register').checked;
  $('refresh').disabled=busy;
}
function clearRemote(){remote=null;$('pms-remote').hidden=true;$('pms-remote-rows').replaceChildren();$('pms-confirm-register').checked=false;}
function render(fillForm=true){
  const state=view.connection;
  if(fillForm){$('pms-name').value=state.integrationName;$('pms-origin').value=state.publicOrigin;$('pms-enabled').checked=state.enabled;}
  $('pms-credentials-status').textContent=state.configured?'Credencial disponível no servidor.':'Cadastre o token e habilite a conexão para consultar.';
  const urls=$('pms-urls');urls.replaceChildren();
  for(const [label,url]of Object.entries(state.callbacks)){const row=node('p');row.append(node('strong',null,label,true),node('code',null,url,true));urls.append(row);}
  const registration={not_registered:'URLs ainda não cadastradas por esta tela.',sending:'Cadastro em andamento.',uncertain:'Resultado do cadastro incerto. Consulte a configuração remota antes de repetir.',confirmed:'URLs confirmadas no PriceLabs. Processamento de preços desativado.'};
  $('pms-registration-state').textContent=registration[state.registration]||registration.not_registered;
  $('pms-register-help').textContent=state.registrationEligible?'Consulte a configuração remota e confirme as URLs antes de cadastrar.':'O cadastro remoto exige a conexão habilitada e esta tela aberta no endereço público HTTPS selecionado.';
  const rows=$('pms-receipts');rows.replaceChildren();
  const types={sync:'Preços',calendar:'Calendário',hook:'Notificação'},outcomes={url_verified:'URL verificada',notification_received:'Notificação recebida',pending_processing:'Pendente de processamento'};
  for(const receipt of view.receipts){const row=node('tr');for(const text of [new Intl.DateTimeFormat(getLocale(),{dateStyle:'short',timeStyle:'short'}).format(new Date(receipt.receivedAt)),types[receipt.kind]||receipt.kind,outcomes[receipt.outcome]||receipt.outcome,receipt.listingId||'—',receipt.dayCount])row.append(node('td',null,text));rows.append(row);}
  if(!view.receipts.length){const row=node('tr'),cell=node('td',null,'Nenhum recebimento registrado.');cell.colSpan=5;row.append(cell);rows.append(row);}
}
function renderRemote(){
  const body=$('pms-remote-rows');body.replaceChildren();
  for(const [label,value]of [['sync_url',remote.syncUrl],['calendar_trigger_url',remote.calendarTriggerUrl],['hook_url',remote.hookUrl]]){const row=node('tr');row.append(node('td',null,label,true),node('td',null,value||translate('Não configurado'),true));body.append(row);}
  $('pms-remote-features').textContent=Object.values(remote.features||{}).some(Boolean)?'Há funcionalidades ativas na integração remota. Esta tela não irá substituí-las.':'Nenhuma funcionalidade avançada ativa.';
  $('pms-remote').hidden=false;
}
async function reload(){
  view=null;clearRemote();$('pms-content').hidden=true;
  view=await requestJson('/api/pricelabs-pms/admin');dirty=false;render();updateTimestamp(view.fetchedAt);$('pms-content').hidden=false;
}
async function run(action){
  if(busy)return;busy=true;error('');message('');controls();
  try{await action();}catch(e){clearRemote();error(e.message);}finally{busy=false;controls();}
}
$('refresh').addEventListener('click',()=>run(reload));
$('pms-connection-form').addEventListener('submit',event=>{event.preventDefault();return run(async()=>{
  try{
    await requestJson('/api/pricelabs-pms/admin/connection',{revision:view.connection.revision,enabled:$('pms-enabled').checked,integrationName:$('pms-name').value,token:$('pms-token').value||null,publicOrigin:$('pms-origin').value});
    await reload();message('Conexão salva no PMS. Nenhuma configuração remota foi alterada.');
  }finally{$('pms-token').value='';}
});});
$('pms-inspect').addEventListener('click',()=>run(async()=>{clearRemote();remote=await requestJson('/api/pricelabs-pms/admin/remote');renderRemote();}));
for(const id of ['pms-name','pms-token','pms-origin','pms-enabled'])for(const event of ['input','change'])$(id).addEventListener(event,()=>{dirty=true;clearRemote();controls();});
$('pms-confirm-register').addEventListener('change',controls);
$('pms-register-form').addEventListener('submit',event=>{event.preventDefault();return run(async()=>{
  if(dirty||!view.connection.registrationEligible||!remote||!$('pms-confirm-register').checked)throw new Error(translate('Consulte e confirme a configuração antes de cadastrar.'));
  try{
    const result=await requestJson('/api/pricelabs-pms/admin/register',{revision:view.connection.revision,remoteRevision:remote.revision,confirm:true});
    await reload();remote=result.remote;renderRemote();message('URLs confirmadas no PriceLabs. Nenhum preço foi publicado.');
  }catch(e){await reload();throw e;}
});});
window.addEventListener('urban-language-change',()=>{if(view){render(false);if(remote)renderRemote();}});
try{await initShell();await run(reload);}catch(e){error(e.message);}
