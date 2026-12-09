# Aba temporária de integração PriceLabs PMS

## Escopo

A página **Integração PriceLabs**, em `/integracao-pricelabs`, é independente de **Precificação** e utiliza a Integration API v2, não a Customer API. Apenas Master/Admin podem abrir a página ou seus endpoints administrativos. Funcionários e proprietários não têm acesso às credenciais ou ao histórico de recebimentos.

A implementação foi feita localmente, sem commit, push, alteração de stack, mudança de DNS ou chamadas com credenciais reais. Um checkpoint do código com os rascunhos anteriores está em `../Backups/antes-aba-integracao-pricelabs-20261209-152310.zip`.

## Fluxo da tela

1. Cadastrar `infinity_urban` e o token recebido, selecionar o endereço público e habilitar a conexão. Esse salvamento é **somente no PMS**, sem chamada ao PriceLabs. Campo de token vazio mantém a credencial anterior.
2. Clicar em **Consultar configuração remota**. O backend faz GET `https://api.pricelabs.co/v2/integration/api/integration`, com os dois headers de autenticação, e retorna somente URLs e funcionalidades. A consulta não é automática ao abrir a página.
3. Após publicar os endpoints no nosso subdomínio, abrir a página naquele endereço HTTPS. A demonstração HTTP local não permite cadastrar URLs reais.
4. Conferir as três URLs, marcar a confirmação e clicar em **Cadastrar URLs no PriceLabs**. O backend relê a configuração remota e verifica sua revisão para evitar sobrescrita concorrente.
5. O POST possui o objeto `integration` exigido pelo Swagger, com `regenerate_token=false` e todas as funcionalidades opcionais desativadas. Não há controle para regenerar o token ou ativar recursos de precificação ainda não implementados.
6. Durante a operação, o PriceLabs pode testar cada URL sem headers com exatamente `{"verify":true}`. Esse formato só é aceito durante a janela de cadastro explícito de até cinco minutos. A janela fecha também em caso de erro.
7. Depois do POST, um novo GET precisa confirmar todas as URLs e as funcionalidades. HTTP 200 isolado não significa que o cadastro ficou confirmado. Resposta perdida ou leitura divergente deixam o resultado incerto e exigem nova consulta.

Endereços gerados:

| Campo PriceLabs | Caminho do PMS |
| --- | --- |
| `sync_url` | `/api/pricelabs-pms/callbacks/sync` |
| `calendar_trigger_url` | `/api/pricelabs-pms/callbacks/calendar` |
| `hook_url` | `/api/pricelabs-pms/callbacks/hook` |

Somente os hosts exatos `app.urbaninfinity.com.br` e `infinityboard.urbaninfinity.com.br` são permitidos, sempre em HTTPS. Nenhuma URL arbitrária ou endereço do restante da infraestrutura pode ser cadastrado. URLs remotas diferentes ou funcionalidades já ativas fazem a operação ser recusada; esta ferramenta não toma posse de uma integração em uso.

## Credenciais e recebimentos

O token é protegido com ASP.NET Data Protection no arquivo privado do catálogo, junto do estado da conexão. Não é devolvido ao navegador nem incluído em mensagens de erro. Os headers de autenticação são ocultados dos logs HTTP. Também é possível fornecer o token pelo segredo de servidor `PriceLabsPms:IntegrationToken`, habilitando a conexão pela página. Nenhuma chave está presente no código público.

As chaves de Data Protection de produção já ficam no volume privado da aplicação. A recuperação do token protegido depende delas. Na demonstração de desenvolvimento, as chaves são efêmeras; uma nova execução pode exigir recadastrar a credencial. A credencial da demonstração é fictícia. Não usar o token real nessa demonstração.

Os três callbacks são os únicos novos caminhos dispensados da autenticação de formulário, pois recebem mensagens externas. Em troca, exigem os headers assinados previstos pelo PriceLabs, conferência HMAC-SHA256 dos bytes exatos, comparação em tempo constante, UUID de requisição e timestamp com tolerância de dez minutos. São aceitos o formato `v1` e o formato sem versão descrito no Swagger. Alteração de espaços no corpo invalida a assinatura.

Mensagens sem assinatura, antigas ou com identidade reutilizada para outro corpo são recusadas. `verify=true` junto de outros campos não permite contornar a autenticação. Há limite de 256 KiB por mensagem e 120 requisições por minuto por origem.

O journal separado `pricelabs-pms.db` mantém até 500 registros de idempotência/metadados e os últimos 50 corpos protegidos. O painel mostra apenas 50 resumos sem token, headers ou corpo bruto. Não usa o banco certificado da Channex nem altera o Supabase.

## O que significa cada resposta

| Mensagem | Resposta |
| --- | --- |
| Teste exato de URL dentro da janela autorizada | HTTP 200, URL verificada |
| Notificação autenticada | HTTP 200 após persistência durável |
| Preços válidos e autenticados | HTTP 503 com `received=true, applied=false`; persistidos como pendentes |
| Pedido válido de calendário | HTTP 503; persistido como pendente |

**Não há publicação de preços nesta etapa.** O contrato descreve HTTP 200 como recebido **e processado**. Por isso, não damos sucesso a preços não aplicados ou a calendário não enviado. O PriceLabs poderá repetir esses pedidos; isso é esperado enquanto o processamento estiver desativado.

Continuam pendentes o onboarding `/listings`, a publicação de calendário e reservas, a aplicação das tarifas com um único responsável por plano, a proteção contra sobrescrita pelo worker antigo e a migração dos anúncios atuais. A liberação da opção Infinity Urban na conta e a certificação continuam sendo processos do PriceLabs. Cadastrar URLs não realiza essas etapas.

## Validação e remoção da aba

`Validar.ps1` inclui testes HTTP com transports falsos e verificações de interface. `Visualizar-PriceLabs.cmd` abre a demonstração isolada; nela qualquer consulta PriceLabs também usa transporte falso. Os testes cobrem credenciais protegidas, CSRF, roles, assinatura, tamanho, repetição, janela de verificação, confirmação remota e zero escritas Channex.

Quando não precisarmos mais da interface temporária, podemos retirar seu item de navegação e a página administrativa. **Os callbacks e o processamento que venham a ser usados pela integração devem permanecer**; apagar esses endpoints quebra a comunicação do PriceLabs.

Referências: [Swagger v2](https://app.swaggerhub.com/apis-docs/PriceLabs/price-labs_connector/2.0.0), [guia de integração](https://help.pricelabs.co/portal/en/kb/articles/building-an-integration-with-pricelabs).
