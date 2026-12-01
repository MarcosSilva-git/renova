# Renova

Controle pessoal de assinaturas e vencimentos (domínios, VPS, softwares, serviços), feito em
**.NET 10 Blazor WebAssembly**. Roda 100% no navegador: sem backend, sem banco, sem servidor de API.

## O que faz

- Contagem regressiva do próximo vencimento, com cores por urgência (vencido / até 7 dias / até 30 / depois)
- Linha do tempo dos próximos 60 dias
- Custo mensal e anual convertido para R$ (USD e EUR com cotação editável ou buscada na hora)
- "Marcar pago" avança o vencimento um ciclo e registra no histórico, com desfazer
- Ciclos mensal, bimestral, trimestral, semestral, anual e bienal
- Filtro por categoria e busca (⌘K / Ctrl+K)
- Tela de login com Google e sincronização entre aparelhos (Firebase)
- Controle de acesso: outras contas pedem acesso e o administrador aprova, recusa ou bloqueia na tela **Acessos**
- Quem paga: **só eu**, **dividido** entre N pessoas (só a sua parte entra no custo) ou **outra pessoa** (você só controla o vencimento)
- Campo Fornecedor sugere os fornecedores já usados (e preenche o link de pagamento)
- Categorias próprias: criar e excluir (só as que não estão em uso) em Ajustes → Categorias
- Arquivar itens (some do painel e dos totais, mantém o histórico) e reativar depois
- Histórico de pagamentos com edição (valor e data) e exclusão (o último pagamento de um item volta o vencimento)
- Histórico de preço: reajustes registrados ao mudar o valor, com indicador na lista
- Gráfico de gastos pagos por mês (últimos 12 meses)
- Cotação de USD/EUR atualizada sozinha uma vez por dia
- Backup: baixar e restaurar um `.json` em Ajustes
- PWA: instalável no celular/computador, abre offline
- Responsivo

## Onde ficam os dados

| Camada | Para quê |
|---|---|
| **Firestore** (Firebase) | Fonte da verdade. Com login Google, os mesmos dados no celular e no computador, atualizados em tempo real |
| `localStorage` | Cache local: o site abre na hora e funciona offline. Sair da conta apaga o cache deste navegador |

- Documento: `users/{uid}/renova/data`, com o JSON completo no campo `json` (formato abaixo).
- Regras de segurança em [`firestore.rules`](firestore.rules): o administrador (e-mail fixo nas regras e em
  `wwwroot/js/renova.js`) sempre tem acesso; as demais contas criam um pedido em `access/{uid}` com status
  `pending` e só leem/gravam os próprios dados depois de `approved`.
- Sincronização: o app guarda a versão em comum com a nuvem. Se só a nuvem mudou, adota a nuvem; se só este
  aparelho mudou, envia; se os dois mudaram (ex.: edição offline), mescla por item e envia.
- O SDK do Firebase (13.4.0) é carregado sob demanda pelo CDN em `wwwroot/js/renova.js`, junto com a configuração
  pública do app web. Se o CDN falhar, o app continua funcionando só com o cache local.

### Configuração do Firebase

1. Authentication → Método de login → **Google** ativado.
2. Authentication → Configurações → Domínios autorizados → `renova.katiauman.com.br` (o `localhost` já vem liberado).
3. Firestore Database (edição Standard, banco `(default)`) com as regras de `firestore.rules`.

### App Check

Impede que a configuração pública do Firebase seja usada fora do site. Usa o **Fraud Defense**
(antigo reCAPTCHA Enterprise; o reCAPTCHA clássico foi descontinuado no App Check).

1. Chave do site criada no projeto `renova-web` do Google Cloud, com os domínios `renova.katiauman.com.br` e `localhost`.
2. Firebase: **App Check → Apps → renova-web → Fraud Defense**, com a chave do site.
3. A mesma chave do site está em `APP_CHECK_SITE_KEY`, em `src/Renova.Web/wwwroot/js/renova.js` (ela é pública).
4. Depois de conferir em **App Check → APIs** que as requisições ao Firestore aparecem como verificadas,
   clique em **Aplicar** (enforce).

## Rodando

Requer o [SDK do .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0).

```bash
dotnet watch --project src/Renova.Web
# testes
dotnet test
```

## Publicando

```bash
dotnet publish src/Renova.Web -c Release -o out
```

O conteúdo de `out/wwwroot` é um site estático: sirva em qualquer hospedagem (nginx na sua VPS, Cloudflare Pages, Netlify…).
Se mudar de domínio, adicione o novo em *Domínios autorizados* do Firebase.

**GitHub Pages:** o workflow em `.github/workflows/deploy.yml` roda os testes, publica e envia para o Pages a cada push na `main`.
O site está em **https://renova.katiauman.com.br** (domínio definido em `src/Renova.Web/wwwroot/CNAME`; no DNS, um CNAME `renova` → `marcossilva-git.github.io`).

## Estrutura

```
Renova.slnx
src/
  Renova.Core/                 regras puras, sem dependência de UI (testáveis)
    Models/Models.cs           Item, Payment, Settings, RenovaData, enums
    Catalog.cs                 categorias, ciclos, moedas
    Domain/Rules.cs            vencimento, urgência, custo mensal, monograma
    Domain/Format.cs           R$ 1.234,56 e "05 dez" (pt-BR feito à mão)
    Domain/DataOps.cs          mescla, exclusão de pagamento e dados de exemplo
    Domain/Sync.cs             decisão de sincronização (local × nuvem), testada
    Serialization/             leitura/validação do JSON (System.Text.Json com source generation)
  Renova.Web/                  Blazor WebAssembly
    Pages/Home.razor           a tela e os fluxos de login/sincronização
    wwwroot/service-worker*.js PWA (cache dos arquivos para abrir offline)
    Components/                Hero, KPIs, linha do tempo, lista, diálogos, toasts
    Services/AppState.cs       estado, cache local e sincronização com o Firestore
    Services/RenovaJs.cs       ponte para wwwroot/js/renova.js
    wwwroot/js/renova.js       Firebase (Auth + Firestore), localStorage, atalhos
    wwwroot/css/app.css        tema (tokens no :root)
tests/
  Renova.Core.Tests/           xUnit: regras, sincronização, JSON
  Renova.Web.Tests/            bUnit: telas (formulário, lista, linha do tempo, histórico, categorias)
```

Decisões:

- **`InvariantGlobalization`**: a formatação pt-BR é feita em `Format.cs`, então o app não baixa os dados de ICU (download menor).
- **Source generation no JSON**: compatível com o trimming do publish, sem reflexão.
- **JS só onde o .NET não alcança**: o SDK do Firebase (login com popup do Google e listener em tempo real do Firestore).
- **Página única sem roteador**: funciona no GitHub Pages sem o truque do `404.html`.

## Próximas atualizações

Veja [ROADMAP.md](ROADMAP.md).

## Formato dos dados

É o conteúdo do campo `json` no Firestore (e do cache local).

```json
{
  "app": "renova",
  "version": 1,
  "updatedAt": "2026-12-01T05:50:00+00:00",
  "settings": { "baseCurrency": "BRL", "rates": { "USD": 5.4, "EUR": 6.2 } },
  "items": [
    {
      "id": "…",
      "name": "katiauman.com.br",
      "provider": "Registro.br",
      "category": "dominio",
      "amount": 40,
      "currency": "BRL",
      "cycle": "yearly",
      "nextDue": "2027-03-10",
      "autoRenew": false,
      "paymentUrl": "https://registro.br",
      "notes": "",
      "createdAt": "…",
      "updatedAt": "…"
    }
  ],
  "payments": [
    { "id": "…", "itemId": "…", "itemName": "katiauman.com.br", "date": "2026-03-08", "dueDate": "2026-03-10", "amount": 40, "currency": "BRL" }
  ]
}
```

- `category`: id de uma categoria de `categories` (padrão: `dominio` · `servidor` · `armazenamento` · `assinatura` · `software` · `outro`)
- `categories`: `[{ "id", "label", "color" }]` — as categorias do usuário
- `cycle`: `monthly` · `bimonthly` · `quarterly` · `semiannual` · `yearly` · `biennial`
- `currency`: `BRL` · `USD` · `EUR`
