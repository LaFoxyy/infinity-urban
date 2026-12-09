# Recuperação de senha

O formulário de recuperação anterior apenas exibia uma mensagem fixa para contatar a administração. Não chamava o Supabase. Foi substituído pelo fluxo completo de envio de email e definição de nova senha.

## Fluxo

1. `POST /api/auth/recovery` valida o email e solicita o envio em `/auth/v1/recover`, usando a configuração pública existente. Não precisa de service role nem altera tabelas.
2. O retorno padrão é `https://app.urbaninfinity.com.br/login`. Esse endereço deve constar nas URLs permitidas em Supabase → Authentication → URL Configuration. O template de recuperação deve usar `{{ .ConfirmationURL }}`. A mensagem genérica não revela se um email está cadastrado.
3. O link padrão do Supabase usa o fluxo implícito e retorna `#access_token=...&type=recovery`. O frontend lê uma vez, limpa imediatamente a URL e envia apenas o access token ao backend pela conexão da aplicação. Não guarda tokens em localStorage/sessionStorage nem usa o refresh token.
4. Também são aceitos templates personalizados que retornam `token_hash` com `type=recovery` para `/login`. O hash é trocado no servidor por uma sessão de recuperação no `/auth/v1/verify`, sempre com o tipo fixo `recovery`. Um hash sem tipo não é aceito.
5. O servidor valida a identidade no Supabase antes de conceder uma capacidade local de recuperação. O cookie contém somente um identificador protegido, HttpOnly e SameSite Strict; o bearer fica na memória do servidor, por até 15 minutos. Há limite de 512 capacidades pendentes. Reiniciar a aplicação encerra capacidades locais; o usuário deve solicitar outro link caso o link anterior já tenha sido consumido.
6. A capacidade local só permite atualizar a senha da identidade validada em `PUT /auth/v1/user`. Não permite escolher ID, email, role ou status. Ela não cria sessão do portal nem contorna a aprovação da conta. A recuperação pode ser solicitada mesmo por quem não consegue entrar no portal.
7. Antes de mudar a senha, a sessão é revalidada no Supabase. Após a confirmação do provedor, a capacidade local é consumida e a sessão de recuperação é encerrada com scope global. O usuário volta ao login. A validade residual de access tokens emitidos por outros clientes segue as regras do Supabase; não prometemos revogação instantânea de todo JWT já emitido.

Todos os POSTs exigem a proteção de formulário existente. O envio de email tem limite próprio de cinco tentativas por IP em 15 minutos; estabelecimento/uso de recuperação têm limite próprio. Restrições de senha e limites do Supabase são respeitados. Erros brutos de SMTP não são devolvidos ao navegador.

O frontend normal continua tratando os links de confirmação de cadastro sem transformá-los em login automático. Links PKCE criados por outro cliente não são trocados sem seu verifier: o usuário recebe orientação para solicitar um novo link pelo nosso formulário.

## Configuração e validação

`Supabase:RecoveryRedirectUrl` é opcional e definido exclusivamente no servidor. Aceita o `/login` nos dois subdomínios da aplicação em HTTPS e loopback HTTP para desenvolvimento. O navegador não escolhe esse destino. Se o allowlist do Supabase não aceitar o retorno solicitado, o Supabase pode usar sua Site URL; é necessário conferir essa configuração antes do uso em produção.

A consulta pública de configurações do projeto confirmou o provedor de email habilitado. Ela não confirma entrega de SMTP nem a lista privada de redirects. Nesta entrega não foi enviado email real nem alterada senha de usuário.

`RecoveryChecks.cs` testa o envio, respostas sem enumeração, CSRF, token inválido/expirado, troca de hash, confirmação da senha, política do provedor, capacidade de uso único e preservação de aprovação/roles. `check-recovery-ui.mjs` testa a interface e a limpeza do link.

A correção só passa a valer no site online após sua publicação. Nenhum commit, push, alteração de configuração Supabase ou deploy é feito automaticamente.

Referências: [Supabase password recovery](https://supabase.com/docs/reference/javascript/auth-resetpasswordforemail), [Auth REST API](https://github.com/supabase/auth/blob/master/openapi.yaml).
