# Renova

Controle pessoal de assinaturas e vencimentos (domínios, VPS, softwares, serviços), feito em
**.NET 10 Blazor WebAssembly**. Roda 100% no navegador: sem backend, sem banco, sem servidor de API.

## O que faz

- Contagem regressiva do próximo vencimento, com cores por urgência (vencido / até 7 dias / até 30 / depois)
- Linha do tempo dos próximos 60 dias
- Custo mensal e anual convertido para R$ (USD e EUR com cotação editável ou buscada na hora)
- "Marcar pago" avança o vencimento um ciclo e registra no histórico, com desfazer
- Ciclos mensal, trimestral, semestral, anual e bienal
- Filtro por categoria e busca (⌘K / Ctrl+K)
- Responsivo

## Onde ficam os dados

| Camada | Para quê |
|---|---|
| `localStorage` | Cópia imediata no navegador: o site abre já com tudo |
| Arquivo `.json` vinculado | Fonte durável. Em Chrome/Edge (desktop) o app grava sozinho no arquivo a cada alteração (File System Access API via JS interop) |
| Exportar / Importar | Plano B para Firefox, Safari e celular |

Ao abrir o site com um arquivo vinculado, o app compara o `updatedAt` do navegador e do arquivo e fica com o mais recente.
Na importação você escolhe **Substituir** ou **Mesclar** (por `id`; em conflito vale o item editado por último).

Dica: guarde o `renova.json` numa pasta do Google Drive / Dropbox / OneDrive para usar em outros dispositivos.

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
A gravação automática no arquivo exige **HTTPS** (ou `localhost`).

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
    Domain/DataOps.cs          mescla e dados de exemplo
    Serialization/             leitura/validação do .json (System.Text.Json com source generation)
  Renova.Web/                  Blazor WebAssembly
    Pages/Home.razor           a tela, fluxos de importação/arquivo
    Components/                Hero, KPIs, linha do tempo, lista, diálogos, toasts
    Services/AppState.cs       estado + localStorage + gravação no arquivo (com debounce)
    Services/RenovaJs.cs       ponte para wwwroot/js/renova.js
    wwwroot/js/renova.js       File System Access API, IndexedDB, download, atalhos
    wwwroot/css/app.css        tema (tokens no :root)
tests/
  Renova.Core.Tests/           xUnit
```

Decisões:

- **`InvariantGlobalization`**: a formatação pt-BR é feita em `Format.cs`, então o app não baixa os dados de ICU (download menor).
- **Source generation no JSON**: compatível com o trimming do publish, sem reflexão.
- **JS só onde o .NET não alcança**: a File System Access API e o IndexedDB (que guarda o "handle" do arquivo entre visitas).
- **Página única sem roteador**: funciona no GitHub Pages sem o truque do `404.html`.

## Formato do arquivo

Compatível com a versão anterior em JavaScript puro.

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

- `category`: `dominio` · `servidor` · `armazenamento` · `assinatura` · `software` · `outro`
- `cycle`: `monthly` · `quarterly` · `semiannual` · `yearly` · `biennial`
- `currency`: `BRL` · `USD` · `EUR`
