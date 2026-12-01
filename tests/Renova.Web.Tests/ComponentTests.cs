using Bunit;
using Microsoft.AspNetCore.Components;
using Renova.Core;
using Renova.Core.Domain;
using Renova.Core.Models;
using Renova.Web.Components;
using Renova.Web.Services;

namespace Renova.Web.Tests;

/// <summary>Base: JS em modo "loose" (o foco automático dos diálogos chama JS) e uma data fixa.</summary>
public abstract class ComponentTest : Bunit.TestContext
{
    protected static readonly DateOnly Today = new(2026, 12, 1);

    protected ComponentTest() => JSInterop.Mode = JSRuntimeMode.Loose;

    protected static DerivedItem D(Item item, RenovaData? data = null) =>
        Rules.Derive(item, (data ?? new RenovaData()).Settings, Today, (data ?? new RenovaData()).Categories);

    protected static Item NewItem(string name, int inDays, decimal amount = 10, string category = "assinatura") => new()
    {
        Id = name, Name = name, Provider = "Fornecedor", Category = category, Amount = amount, Currency = "BRL",
        Cycle = Cycle.Monthly, NextDue = Today.AddDays(inDays),
    };
}

public class KpiCardsTests : ComponentTest
{
    [Fact]
    public void Custo_mensal_mostra_so_falta_pagar_a_direita()
    {
        var cut = RenderComponent<KpiCards>(ps => ps
            .Add(p => p.Summary, new Summary(3, 713, 716, false, 7, 0))
            .Add(p => p.ToPay, new MonthToPay(new DateOnly(2026, 12, 1), 423, 7, 100, false)));

        var first = cut.FindAll(".kpi")[0];
        Assert.Contains("R$ 713", first.TextContent);
        Assert.Equal("falta pagar R$ 423", first.QuerySelector(".tag")!.TextContent.Trim());
        Assert.Contains("dezembro", first.QuerySelector(".tag")!.GetAttribute("title"));
        Assert.Contains("tudo em dia", cut.Markup);
    }

    [Fact]
    public void Itens_criticos_aparecem_em_vermelho()
    {
        var cut = RenderComponent<KpiCards>(ps => ps
            .Add(p => p.Summary, new Summary(3, 100, 100, false, 3, 2))
            .Add(p => p.ToPay, new MonthToPay(Today, 0, 0, 0, false)));

        Assert.Equal("2 críticos", cut.Find(".tag-red").TextContent.Trim());
    }
}

public class TimelineCardTests : ComponentTest
{
    private IRenderedComponent<TimelineCard> Render(params Item[] items) =>
        RenderComponent<TimelineCard>(ps => ps
            .Add(p => p.Items, items.Select(i => D(i)).OrderBy(d => d.Days).ToList())
            .Add(p => p.Today, Today));

    [Fact]
    public void Vencimentos_proximos_viram_uma_barra_e_unicos_continuam_bolinha()
    {
        var cut = Render(
            NewItem("Internet", 9), NewItem("YouTube", 10),
            NewItem("Dentista", 16), NewItem("Netflix", 17), NewItem("Claude", 18),
            NewItem("Plano de Saúde", 31));

        var ranges = cut.FindAll(".timeline-h .pt.range");
        Assert.Equal(2, ranges.Count);
        Assert.Contains("2 vencimentos", ranges[0].TextContent);
        Assert.Contains("3 vencimentos", ranges[1].TextContent);
        Assert.Contains("Netflix", ranges[1].GetAttribute("title"));

        var single = cut.FindAll(".timeline-h .pt:not(.range)");
        Assert.Contains("Plano de Saúde", Assert.Single(single).TextContent);
    }

    [Fact]
    public void Agenda_do_celular_agrupa_por_periodo()
    {
        // 01/12/2026 é terça: "esta semana" vai até domingo 06/12
        var cut = Render(NewItem("Hoje", 0), NewItem("Sábado", 4), NewItem("Dia 10", 9), NewItem("Dia 20", 19), NewItem("Janeiro", 40));

        var titles = cut.FindAll(".agenda-title").Select(t => t.TextContent.Trim()).ToList();
        Assert.Equal(new[] { "Esta semana", "Próxima semana", "Ainda em dezembro", "Janeiro 2027" }, titles);
        Assert.Equal("hoje", cut.FindAll(".agenda-date")[0].TextContent.Trim());
        Assert.Equal("sáb 05", cut.FindAll(".agenda-date")[1].TextContent.Trim());
    }

    [Fact]
    public void Sem_vencimentos_mostra_aviso() =>
        Assert.Contains("Nada vence nos próximos 60 dias", Render(NewItem("Longe", 90)).Markup);
}

public class ItemDialogTests : ComponentTest
{
    private IRenderedComponent<ItemDialog> RenderNew(Action<Item>? onSave = null) =>
        RenderComponent<ItemDialog>(ps => ps
            .Add(p => p.Today, Today)
            .Add(p => p.Categories, new RenovaData().Categories)
            .Add(p => p.Providers, new[] { new ProviderHint("Registro.br", "https://registro.br", "dominio") })
            .Add(p => p.People, new[] { "Heloísa" })
            .Add(p => p.OnSave, (Item i) => onSave?.Invoke(i)));

    [Fact]
    public void Novo_item_comeca_com_valor_vazio_e_sem_setinhas()
    {
        var cut = RenderNew();
        var amount = cut.Find("input.no-spin");
        Assert.Equal("", amount.GetAttribute("value") ?? "");
        Assert.Equal("0,00", amount.GetAttribute("placeholder"));
    }

    [Fact]
    public void Salvar_vazio_mostra_validacao()
    {
        var saved = false;
        var cut = RenderNew(_ => saved = true);

        cut.Find("form").Submit();

        Assert.False(saved);
        Assert.Contains("Informe o nome.", cut.Markup);
        Assert.Contains("Informe o valor.", cut.Markup);
    }

    [Fact]
    public void Dividido_mostra_campos_e_calcula_a_minha_parte()
    {
        Item? saved = null;
        var cut = RenderNew(i => saved = i);

        cut.Find("input[placeholder='ex.: katiauman.com.br']").Change("YouTube Premium");
        cut.Find("input.no-spin").Change("60");
        cut.FindAll(".segmented button").Single(b => b.TextContent == "Dividido").Click();
        cut.FindAll(".share input.no-spin")[0].Change("4");

        Assert.Contains("Sua parte: R$ 15,00/mês", cut.Find(".share-hint").TextContent);
        Assert.Equal("people-options", cut.Find(".share input[list]").GetAttribute("list"));

        cut.Find("form").Submit();

        Assert.NotNull(saved);
        Assert.Equal(60m, saved!.Amount);
        Assert.Equal(ShareMode.Split, saved.Share);
        Assert.Equal(4, saved.SplitCount);
        Assert.Equal(0.25m, saved.MyShare);
    }

    [Fact]
    public void Fornecedor_conhecido_preenche_link_e_categoria()
    {
        Item? saved = null;
        var cut = RenderNew(i => saved = i);

        cut.Find("input[placeholder='ex.: katiauman.com.br']").Change("meusite.com.br");
        cut.Find("input[list='provider-options']").Change("registro.br");
        cut.Find("input.no-spin").Change("40");
        cut.Find("form").Submit();

        Assert.Equal("Registro.br", saved!.Provider);
        Assert.Equal("https://registro.br", saved.PaymentUrl);
        Assert.Equal("dominio", saved.Category);
    }

    [Fact]
    public void Edicao_mostra_reajustes()
    {
        var item = NewItem("Netflix", 10, 44.90m);
        item.PriceHistory.Add(new PriceChange { Date = Today, FromAmount = 39.90m, ToAmount = 44.90m });

        var cut = RenderComponent<ItemDialog>(ps => ps
            .Add(p => p.Item, item)
            .Add(p => p.Today, Today)
            .Add(p => p.Categories, new RenovaData().Categories));

        Assert.Contains("R$ 39,90 → R$ 44,90 (+12,5%)", cut.Find(".price-history").TextContent);
    }
}

public class ItemsCardTests : ComponentTest
{
    [Fact]
    public void Lista_mostra_parte_dividida_quem_paga_e_reajuste_recente()
    {
        var yt = NewItem("YouTube", 10, 60);
        yt.Share = ShareMode.Split;
        yt.SplitCount = 4;
        var site = NewItem("heloisasilva.com.br", 20, 40, "dominio");
        site.Share = ShareMode.Others;
        site.SharedWith = "Heloísa";
        var nf = NewItem("Netflix", 5, 44.90m);
        nf.PriceHistory.Add(new PriceChange { Date = Today.AddDays(-10), FromAmount = 39.90m, ToAmount = 44.90m });

        var items = new[] { nf, yt, site }.Select(i => D(i)).ToList();
        var cut = RenderComponent<ItemsCard>(ps => ps
            .Add(p => p.Items, items)
            .Add(p => p.Visible, items)
            .Add(p => p.Categories, new RenovaData().Categories)
            .Add(p => p.Today, Today));

        var prices = cut.FindAll(".cell-price").Select(e => e.TextContent).ToList();
        Assert.Contains("+12,5%", prices[0]);
        Assert.Contains("sua parte R$ 15,00", prices[1]);
        Assert.Contains("pago por Heloísa", prices[2]);

        var tabs = cut.FindAll(".tabs button").Select(b => b.TextContent.Trim()).ToList();
        Assert.Contains(tabs, t => t.StartsWith("Todos"));
        Assert.Contains(tabs, t => t.StartsWith("Domínio"));
    }

    [Fact]
    public void Categoria_some_da_linha_quando_filtro_e_ela()
    {
        var site = NewItem("silvadev.com.br", 20, 40, "dominio");
        site.Provider = "Registro.br";
        var items = new[] { D(site) }.ToList();

        string Sub(string filter) => RenderComponent<ItemsCard>(ps => ps
            .Add(p => p.Items, items)
            .Add(p => p.Visible, items)
            .Add(p => p.Categories, new RenovaData().Categories)
            .Add(p => p.Filter, filter)
            .Add(p => p.Today, Today)).Find(".item-sub").TextContent;

        Assert.Equal("Registro.br · Domínio", Sub("all"));
        Assert.Equal("Registro.br", Sub("dominio"));
    }
}

public class CategoriesDialogTests : ComponentTest
{
    [Fact]
    public void So_categoria_sem_uso_pode_ser_excluida()
    {
        var removed = new List<string>();
        var cut = RenderComponent<CategoriesDialog>(ps => ps
            .Add(p => p.Categories, new RenovaData().Categories)
            .Add(p => p.Usage, id => id == "dominio" ? 3 : 0)
            .Add(p => p.OnRemove, id => { removed.Add(id); return Task.FromResult<string?>(null); }));

        var rows = cut.FindAll(".category-list li");
        var dominio = rows.Single(r => r.TextContent.Contains("Domínio"));
        Assert.True(dominio.QuerySelector("button")!.HasAttribute("disabled"));
        Assert.Contains("3 itens", dominio.TextContent);

        rows.Single(r => r.TextContent.Contains("Software")).QuerySelector("button")!.Click();
        Assert.Equal(new[] { "software" }, removed);
    }

    [Fact]
    public void Criar_categoria_envia_nome_e_cor()
    {
        (string Label, string Color)? added = null;
        var cut = RenderComponent<CategoriesDialog>(ps => ps
            .Add(p => p.Categories, new RenovaData().Categories)
            .Add(p => p.OnAdd, (label, color) => { added = (label, color); return Task.FromResult<string?>(null); }));

        cut.Find(".category-new input").Input("Streaming");
        cut.FindAll(".swatch")[0].Click();
        cut.Find(".category-new").Submit();

        Assert.NotNull(added);
        Assert.Equal(("Streaming", Catalog.CategoryColors[0]), added!.Value);
    }
}

public class HistoryDialogTests : ComponentTest
{
    [Fact]
    public void Editar_pagamento_envia_data_e_valor()
    {
        (string Id, DateOnly Date, decimal Amount)? updated = null;
        var data = new RenovaData
        {
            Payments = [new() { Id = "p1", ItemName = "Internet", Date = Today, DueDate = Today, Amount = 100 }],
        };
        var cut = RenderComponent<HistoryDialog>(ps => ps
            .Add(p => p.Data, data)
            .Add(p => p.Today, Today)
            .Add(p => p.OnUpdate, (id, date, amount) => { updated = (id, date, amount); return Task.FromResult<string?>(null); }));

        cut.Find("button[title='Editar pagamento']").Click();
        cut.Find(".history-edit input[type=date]").Change("2026-11-28");
        cut.Find(".history-edit input[type=number]").Change("89.9");
        cut.Find(".history-edit").Submit();

        Assert.NotNull(updated);
        Assert.Equal(("p1", new DateOnly(2026, 11, 28), 89.9m), updated!.Value);
        Assert.Empty(cut.FindAll(".history-edit")); // fecha o formulário depois de salvar
    }

    [Fact]
    public void Custo_do_ano_conta_so_a_minha_parte()
    {
        var data = new RenovaData
        {
            Payments =
            [
                new() { Id = "a", ItemName = "YouTube", Date = Today, DueDate = Today, Amount = 60, MyShare = 0.25m },
                new() { Id = "b", ItemName = "Internet", Date = Today, DueDate = Today, Amount = 100 },
            ],
        };
        var cut = RenderComponent<HistoryDialog>(ps => ps.Add(p => p.Data, data).Add(p => p.Today, Today));

        Assert.Contains("R$ 115,00", cut.Find("p.muted strong").TextContent);
        Assert.Contains("sua parte R$ 15,00", cut.Markup);
    }
}

public class AccessibilityTests : ComponentTest
{
    [Fact]
    public void Dialogo_tem_nome_e_nao_cria_landmarks_extras()
    {
        var cut = RenderComponent<ItemDialog>(ps => ps.Add(p => p.Today, Today).Add(p => p.Categories, new RenovaData().Categories));

        var dialog = cut.Find("[role=dialog]");
        Assert.Equal("true", dialog.GetAttribute("aria-modal"));
        Assert.Equal("Novo item", cut.Find("#" + dialog.GetAttribute("aria-labelledby")).TextContent.Trim());
        Assert.Empty(cut.FindAll("header, footer"));
        Assert.Contains(JSInterop.Invocations, i => i.Identifier == "renovaFocus.trap");
    }

    [Fact]
    public void Botoes_de_alternancia_usam_aria_pressed()
    {
        var cut = RenderComponent<ItemDialog>(ps => ps.Add(p => p.Today, Today).Add(p => p.Categories, new RenovaData().Categories));

        var buttons = cut.FindAll(".segmented button");
        Assert.Equal(new[] { "true", "false", "false" }, buttons.Select(b => b.GetAttribute("aria-pressed")));
        buttons[2].Click();
        Assert.Equal("true", cut.FindAll(".segmented button")[2].GetAttribute("aria-pressed"));
    }
}
