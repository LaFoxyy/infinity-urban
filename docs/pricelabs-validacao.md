# Precificação: validação local antes da migração

## Estado desta entrega

Esta implementação é uma área de preparação, não uma migração concluída. O único acesso disponibilizado até agora é o login do PriceLabs. Nenhuma credencial real foi cadastrada nesta entrega, e nenhum sistema externo foi modificado.

O menu **Precificação** permite à equipe consultar os apartamentos do PMS, selecionar um anúncio existente no PriceLabs por **provedor + ID**, preparar seu vínculo a uma tarifa manual por apartamento da Channex, guardar regras e conferir uma prévia diária com margens. A ação também está nos três pontos dos cards de apartamentos em Acomodações.

| Função | Disponibilidade |
| --- | --- |
| Consultar prédios, apartamentos e planos tarifários | Usa os leitores existentes da Channex |
| Consultar anúncios e diárias PriceLabs | Implementado; precisa de Customer API habilitada e chave no servidor |
| Vincular anúncio existente | Rascunho local, com validação de identidade, moeda, prédio e tarifa |
| Mínimo/base/máximo e estadia mínima | Rascunho local; não substitui configurações existentes |
| Airbnb +10% / Booking +20% | Prévia sobre a diária de acomodação, sem taxas e adicionais |
| Criar um anúncio novo no PriceLabs | Solicitação local pendente; exige acesso de integração para PMS |
| Publicar preços/regras/margens | Desativado; não existe endpoint de ativação nesta entrega |
| Importar conteúdo, fotos e taxas da Guesty/Airbnb | Não implementado nesta etapa; requer acesso e validação dos campos |
| Restaurar configurações | Histórico dos últimos 100 pontos anteriores de vínculos, regras e margens locais |

Não deduzimos disponibilidade a partir de `booking_status` ou `unbookable` do PriceLabs. Reservas e bloqueios permanecem no fluxo operacional atual. Também não transformamos taxas, descontos semanais/mensais ou regras LOS em uma diária equivalente; a prévia sinaliza a necessidade de conferência. Os preços consultados são os últimos calculados na origem, sem disparar refresh ou sync.

## Configuração de consulta (somente após habilitação)

A configuração padrão é `PriceLabs:Enabled=false`. Para consultar uma conta real, configurar no servidor privado `PriceLabs__Enabled=true` e `PriceLabs__ApiKey` com a chave da **Customer API**. Nunca colocar a chave em appsettings público, GitHub, captura de tela ou JavaScript. Habilitar consulta não habilita publicação. O uso da Customer API pode ter cobrança própria; confirmar na conta antes de ativar.

O cliente HTTP aceita somente o host fixo `https://api.pricelabs.co`, não segue redirecionamentos e omite os headers sensíveis dos logs. Tem apenas duas operações externas: GET `/v1/listings` e POST `/v1/listing_prices` (consulta documentada). Não existe escrita em `/v1/listings`, refresh, sync ou envio ARI novo.

Somente Master/Admin podem alterar rascunhos. Funcionários aprovados podem consultar; proprietários não recebem dados da conta PriceLabs. Todos os POSTs passam pela proteção de formulário existente.

## Antes de liberar a operação real

1. Habilitar a API da conta para consultar os anúncios existentes e obter o acesso à Integration API para criação automática de novos anúncios. O login não substitui essas permissões.
2. Receber a relação apartamento → anúncio Airbnb/Booking → anúncio/provedor PriceLabs → room/tarifa Channex. Não associar automaticamente pelo nome.
3. Consultar a Guesty para preservar conteúdo, taxas, fotos, margens e regras atuais. Não assumir que toda configuração citada como “no PriceLabs” é distribuída pelo conector escolhido.
4. Definir uma única rota de preços e a origem de cada regra. Migrar preservando as personalizações existentes; não duplicar anúncios nem cobrar margens duas vezes.
5. Implementar o transporte de produção e impedir que o worker original reenvie tarifas/restrições antigas para os planos gerenciados pelo PriceLabs, incluindo full-sync, retries e onboarding. Esta entrega **não** faz esse corte e não altera os 52 arquivos preservados. Uma camada adicional deve ser validada antes de qualquer ativação.
6. Implementar os contratos de criação/listings, calendário, reservas e callbacks autenticados exigidos pela integração PMS. Não declarar a criação remota concluída apenas porque existe uma solicitação local.
7. Validar um apartamento autorizado em cada canal, conferir margens/taxas e leitura de retorno. Só depois expandir e desativar a rota antiga correspondente.

## Retorno

O histórico da tela restaura apenas `pricing-workspace-v1.json`, no catálogo privado do ambiente. Não altera o banco operacional nem desfaz configurações de outros sistemas. Restaurar um snapshot antigo não publica seus valores. Prévia revalida moeda, apartamento e tarifa novamente.

O código anterior foi preservado fora do repositório em `../Backups/antes-pricelabs-20261203-102928/codigo.zip`, com hashes em `manifesto.json`. Commit de referência: `5d9b480141d0e8d4f7377107ce50b1c61acb93ca`. Trabalho isolado na branch local `feature/pricelabs-validacao`, sem commit ou push automático.

Para consultar a versão anterior sem sobrescrever dados privados, extrair esse ZIP em **outra pasta vazia**. O backup inclui os 197 arquivos versionados do código, sem `.git`, credenciais ou dados operacionais. Ele não substitui o backup do volume de produção. Não rodar uma segunda instância de produção consumindo o feed Channex.

## Verificação

Executar `Validar.ps1`. Os testes usam transports falsos e dados temporários separados; nenhum worker de produção é iniciado. A opção `--preview` do executável de checks usa contas e integrações simuladas, nunca credenciais reais.

Para conferir as telas, executar **Visualizar-PriceLabs.cmd**, manter a janela aberta e acessar `http://localhost:5190/login`. Conta fictícia: `test@example.com` / `valid-test-password`. O atalho compila o executável de testes, substitui todos os transports externos e remove os workers de integração. Não usar `Iniciar.cmd` para testar essa demonstração, pois esse é o inicializador da configuração operacional existente.

Referências: [Customer API](https://help.pricelabs.co/portal/en/kb/articles/pricelabs-api), [anúncios](https://developers.pricelabs.co/customer-api/api-reference/customer-api/listings/all-listings), [consulta de preços](https://developers.pricelabs.co/customer-api/api-reference/customer-api/prices/for-listings), [integração PMS](https://help.pricelabs.co/portal/en/kb/articles/building-an-integration-with-pricelabs), [integração Channex e conflito entre escritores](https://help.pricelabs.co/portal/en/kb/articles/how-to-integrate-pricelabs-with-channex).
