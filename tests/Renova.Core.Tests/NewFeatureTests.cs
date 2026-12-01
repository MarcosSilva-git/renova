using Renova.Core.Domain;
using Renova.Core.Models;
using Renova.Core.Serialization;

namespace Renova.Core.Tests;

public class SyncPlannerTests
{
    private static readonly DateTimeOffset T1 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T2 = new(2026, 12, 1, 11, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T3 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static RenovaData With(DateTimeOffset? at, int items = 1)
    {
        var d = new RenovaData { UpdatedAt = at };
        for (var i = 0; i < items; i++) d.Items.Add(new Item { Id = $"i{i}", Name = $"item {i}" });
        return d;
    }

    [Fact]
    public void Mesma_versao_esta_em_dia() =>
        Assert.Equal(SyncAction.InSync, SyncPlanner.Decide(With(T1), With(T1), T1.UtcTicks));

    [Fact]
    public void So_a_nuvem_mudou_adota_a_nuvem() =>
        Assert.Equal(SyncAction.TakeCloud, SyncPlanner.Decide(With(T1), With(T2), T1.UtcTicks));

    [Fact]
    public void So_o_local_mudou_envia() =>
        Assert.Equal(SyncAction.Upload, SyncPlanner.Decide(With(T2), With(T1), T1.UtcTicks));

    [Fact]
    public void Os_dois_mudaram_mescla() =>
        Assert.Equal(SyncAction.Merge, SyncPlanner.Decide(With(T2), With(T3), T1.UtcTicks));

    [Fact]
    public void Aparelho_novo_sem_dados_adota_a_nuvem() =>
        Assert.Equal(SyncAction.TakeCloud, SyncPlanner.Decide(With(null, items: 0), With(T1), null));

    [Fact]
    public void Primeiro_login_com_dados_dos_dois_lados_mescla() =>
        Assert.Equal(SyncAction.Merge, SyncPlanner.Decide(With(T1), With(T2), null));
}

public class PaymentRemovalTests
{
    private static (RenovaData Data, Item Item, Payment Payment) Paid()
    {
        var item = new Item { Id = "vps", Name = "VPS", Cycle = Cycle.Monthly, NextDue = new DateOnly(2027, 1, 3) };
        var payment = new Payment { Id = "p1", ItemId = "vps", DueDate = new DateOnly(2026, 12, 3), Date = new DateOnly(2026, 12, 1), Amount = 10 };
        var data = new RenovaData { Items = [item], Payments = [payment] };
        return (data, item, payment);
    }

    [Fact]
    public void Excluir_o_ultimo_pagamento_volta_o_vencimento()
    {
        var (data, item, _) = Paid();

        var result = DataOps.RemovePayment(data, "p1");

        Assert.True(result.Found);
        Assert.True(result.DueDateReverted);
        Assert.Equal(new DateOnly(2026, 12, 3), item.NextDue);
        Assert.Empty(data.Payments);
    }

    [Fact]
    public void Excluir_pagamento_antigo_nao_mexe_no_vencimento()
    {
        var (data, item, _) = Paid();
        item.NextDue = new DateOnly(2027, 2, 3); // já foi pago de novo depois

        var result = DataOps.RemovePayment(data, "p1");

        Assert.True(result.Found);
        Assert.False(result.DueDateReverted);
        Assert.Equal(new DateOnly(2027, 2, 3), item.NextDue);
    }

    [Fact]
    public void Pagamento_inexistente() => Assert.False(DataOps.RemovePayment(Paid().Data, "x").Found);
}

public class ArchiveAndSpendTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);

    [Fact]
    public void Arquivados_saem_do_painel_e_dos_totais()
    {
        var data = new RenovaData
        {
            Items =
            [
                new() { Id = "a", Name = "ativo", Amount = 10, NextDue = Today.AddDays(5) },
                new() { Id = "b", Name = "arquivado", Amount = 99, NextDue = Today.AddDays(1), Archived = true },
            ],
        };

        var active = Rules.DeriveAll(data, Today);
        var archived = Rules.DeriveArchived(data, Today);

        Assert.Equal("a", Assert.Single(active).Item.Id);
        Assert.Equal("b", Assert.Single(archived).Item.Id);
        Assert.Equal(10m, Rules.Summarize(active).Monthly);
    }

    [Fact]
    public void Gasto_por_mes_converte_e_agrupa()
    {
        var data = new RenovaData
        {
            Settings = new Settings { Rates = new() { ["USD"] = 5m } },
            Payments =
            [
                new() { Id = "1", Date = new DateOnly(2026, 12, 1), Amount = 10, Currency = "USD" },
                new() { Id = "2", Date = new DateOnly(2026, 12, 20), Amount = 40, Currency = "BRL" },
                new() { Id = "3", Date = new DateOnly(2026, 11, 5), Amount = 35, Currency = "BRL" },
                new() { Id = "4", Date = new DateOnly(2025, 11, 5), Amount = 999, Currency = "BRL" },
            ],
        };

        var months = Rules.SpendByMonth(data, Today);

        Assert.Equal(12, months.Count);
        Assert.Equal(new DateOnly(2026, 1, 1), months[0].Month);
        Assert.Equal(90m, months[^1].Total);
        Assert.Equal(35m, months[^2].Total);
        Assert.Equal(125m, months.Sum(m => m.Total));
    }

    [Fact]
    public void Arquivado_e_data_da_cotacao_vao_e_voltam_no_json()
    {
        var data = new RenovaData
        {
            Settings = new Settings { RatesUpdatedAt = new DateOnly(2026, 12, 1) },
            Items = [new() { Id = "a", Name = "x", NextDue = Today, Archived = true }],
        };

        var back = DataSerializer.Parse(DataSerializer.Serialize(data));

        Assert.True(back.Ok);
        Assert.True(back.Data!.Items[0].Archived);
        Assert.Equal(new DateOnly(2026, 12, 1), back.Data.Settings.RatesUpdatedAt);
    }
}
