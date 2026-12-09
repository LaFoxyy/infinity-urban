import {initLanguage} from './i18n.js';
import {recoveryLink} from './recovery-link.js';
let recoveryInput=recoveryLink(location);
if(location.hash||recoveryInput)history.replaceState(null,'',location.pathname);
initLanguage();
const $ = (id) => document.getElementById(id);
let csrfToken;
let mode = 'login';
let busy = false;

function feedback(message,success=false) {
  $('feedback').textContent = message;
  $('feedback').hidden = !message;
  $('feedback').dataset.tone=success?'success':'error';
  $('feedback').setAttribute('role',success?'status':'alert');
}

function setMode(next, focus = true) {
  if (busy) return;
  mode = next;
  feedback('');
  $('tabs').hidden = next === 'recovery'||next==='reset';
  $('panel-login').hidden = next !== 'login';
  $('panel-signup').hidden = next !== 'signup';
  $('recovery-form').hidden = next !== 'recovery';
  $('password-reset-form').hidden=next!=='reset';
  $('description').textContent = next==='reset'?'Defina sua nova senha':next === 'recovery' ? 'Informe seu e-mail para redefinir a senha' : 'Acesse sua conta ou solicite cadastro';
  for (const value of ['login', 'signup']) {
    $(`tab-${value}`).setAttribute('aria-selected', String(next === value));
    $(`tab-${value}`).tabIndex = next === value ? 0 : -1;
  }
  if (next !== 'login') $('login-password').value = '';
  if (next !== 'signup') $('signup-password').value = '';
  if (focus) $(next==='reset'?'reset-password':next === 'signup' ? 'signup-name' : `${next}-email`).focus();
}

async function initializeForm() {
  const response = await fetch('/api/auth/form', { cache: 'no-store', credentials: 'same-origin' });
  if (!response.ok) throw new Error('Não foi possível preparar o login. Atualize a página.');
  csrfToken = (await response.json()).csrfToken;
}

async function api(path, body) {
  if (!csrfToken) await initializeForm();
  const response = await fetch(path, {
    method: 'POST', credentials: 'same-origin', cache: 'no-store',
    headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': csrfToken },
    body: JSON.stringify(body), signal: AbortSignal.timeout(20000),
  });
  const data = await response.json().catch(() => ({}));
  if (!response.ok) {
    if (response.status === 400) csrfToken = undefined;
    throw new Error(response.status === 429 ? 'Muitas tentativas. Aguarde um minuto para tentar novamente.' : data.error || 'Não foi possível concluir. Tente novamente.');
  }
  return data;
}

async function showSession() {
  const response = await fetch('/api/auth/session', { cache: 'no-store', credentials: 'same-origin', signal: AbortSignal.timeout(20000) });
  if (response.status === 401) {
    $('auth-card').hidden = false;
    $('session-card').hidden = true;
    return false;
  }
  if (!response.ok) throw new Error('Não foi possível verificar sua sessão. Tente novamente.');
  const user = await response.json();
  if (user.member?.isOperator || user.member?.isRestrictedOwner) { location.replace('/acomodacoes'); return true; }
  $('session-email').textContent = user.email;
  $('auth-card').hidden = true;
  $('session-card').hidden = false;
  $('login-password').value = '';
  csrfToken = undefined;
  return true;
}

for (const value of ['login', 'signup']) {
  $(`tab-${value}`).addEventListener('click', () => setMode(value, false));
  $(`tab-${value}`).addEventListener('keydown', (event) => {
    if (['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(event.key)) {
      event.preventDefault();
      const next = event.key === 'Home' ? 'login' : event.key === 'End' ? 'signup' : value === 'login' ? 'signup' : 'login';
      setMode(next, false);
      $(`tab-${next}`).focus();
    }
  });
}
$('forgot-password').addEventListener('click', () => setMode('recovery'));
$('back-to-login').addEventListener('click', () => setMode('login'));
for (const button of document.querySelectorAll('[data-password]')) {
  button.addEventListener('click', () => {
    const input = $(button.dataset.password);
    const show = input.type === 'password';
    input.type = show ? 'text' : 'password';
    button.setAttribute('aria-label', show ? 'Ocultar senha' : 'Mostrar senha');
    button.setAttribute('aria-pressed', String(show));
  });
}

$('login-form').addEventListener('submit', async (event) => {
  event.preventDefault();
  if (busy) return;
  busy = true;
  feedback('');
  const button = event.currentTarget.querySelector('[type=submit]');
  button.disabled = true;
  button.textContent = 'Entrando…';
  try {
    await api('/api/auth/login', { email: $('login-email').value.trim(), password: $('login-password').value });
    if (!await showSession()) throw new Error('Sua sessão expirou. Entre novamente.');
  } catch (error) {
    feedback(error instanceof TypeError || error.name === 'TimeoutError' ? 'Verifique sua conexão e tente novamente.' : error.message);
    $('login-password').value = '';
  } finally {
    busy = false;
    button.disabled = false;
    button.textContent = 'Entrar';
  }
});

$('signup-form').addEventListener('submit',async event=>{
  event.preventDefault();if(busy)return;busy=true;feedback('');
  const button=event.currentTarget.querySelector('[type=submit]');button.disabled=true;button.textContent='Enviando cadastro…';
  try{
    const result=await api('/api/auth/signup',{fullName:$('signup-name').value.trim(),email:$('signup-email').value.trim(),password:$('signup-password').value});
    $('signup-password').value='';$('login-email').value=$('signup-email').value.trim();busy=false;setMode('login',false);feedback(result.message);
  }catch(error){feedback(error instanceof TypeError||error.name==='TimeoutError'?'Verifique sua conexão e tente novamente.':error.message);}
  finally{busy=false;button.disabled=false;button.textContent='Criar conta';}
});
$('recovery-form').addEventListener('submit',async event=>{
  event.preventDefault();if(busy)return;busy=true;feedback('');
  const button=event.currentTarget.querySelector('[type=submit]');button.disabled=true;button.textContent='Enviando link…';
  try{const result=await api('/api/auth/recovery',{email:$('recovery-email').value.trim()});feedback(result.message,true);}
  catch(error){feedback(error instanceof TypeError||error.name==='TimeoutError'?'Verifique sua conexão e tente novamente.':error.message);}
  finally{busy=false;button.disabled=false;button.textContent='Enviar link de redefinição';}
});
$('password-reset-form').addEventListener('submit',async event=>{
  event.preventDefault();if(busy)return;
  if($('reset-password').value!==$('reset-confirm').value){feedback('As senhas não coincidem.');return;}
  busy=true;feedback('');const button=event.currentTarget.querySelector('[type=submit]');button.disabled=true;button.textContent='Salvando senha…';
  try{
    const result=await api('/api/auth/recovery/password',{password:$('reset-password').value,confirmPassword:$('reset-confirm').value});
    csrfToken=undefined;busy=false;setMode('login',false);feedback(result.message,true);
  }catch(error){feedback(error instanceof TypeError||error.name==='TimeoutError'?'Verifique sua conexão e tente novamente.':error.message);}
  finally{busy=false;button.disabled=false;button.textContent='Salvar nova senha';$('reset-password').value='';$('reset-confirm').value='';}
});
$('reset-new-link').addEventListener('click',()=>setMode('recovery'));

$('logout').addEventListener('click', async () => {
  $('logout').disabled = true;
  try {
    const result = await api('/api/auth/logout', {});
    $('session-card').hidden = true;
    $('auth-card').hidden = false;
    csrfToken = undefined;
    setMode('login');
    if (!result.revoked) feedback('Você saiu deste portal. Não foi possível confirmar o encerramento da sessão no serviço de autenticação.');
  } catch {
    $('session-feedback').textContent = 'Não foi possível sair. Verifique sua conexão e tente novamente.';
    $('session-feedback').hidden = false;
  } finally { $('logout').disabled = false; }
});

async function initializeAuth(){
  if(recoveryInput){
    $('auth-card').hidden=false;$('session-card').hidden=true;setMode('recovery',false);
    try{
      await initializeForm();
      if(recoveryInput.invalid)throw new Error('O link de recuperação é inválido ou expirou. Solicite um novo link.');
      await api('/api/auth/recovery/session',recoveryInput);setMode('reset');
    }finally{recoveryInput=null;}
  }else{await initializeForm();await showSession();}
}
initializeAuth().catch(error=>feedback(error.message));
window.addEventListener('pageshow', (event) => { if (event.persisted&&mode!=='reset'&&mode!=='recovery') showSession().catch(() => location.reload()); });
