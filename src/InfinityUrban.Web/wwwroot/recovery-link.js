// Read once, then remove secrets from the address bar before any network request.
export function recoveryLink(location){
  const fragment=new URLSearchParams((location.hash||'').replace(/^#/,''));
  const query=new URLSearchParams(location.search||'');
  const type=fragment.get('type')||query.get('type');
  if(fragment.has('error')||query.has('error')||query.has('code'))return{invalid:true};
  if(type!=='recovery')return query.has('token_hash')?{invalid:true}:null;
  const accessToken=fragment.get('access_token'),tokenHash=fragment.get('token_hash')||query.get('token_hash');
  if((!!accessToken===!!tokenHash)||accessToken?.length>8192||tokenHash?.length>512)return{invalid:true};
  return{accessToken:accessToken||null,tokenHash:tokenHash||null};
}
