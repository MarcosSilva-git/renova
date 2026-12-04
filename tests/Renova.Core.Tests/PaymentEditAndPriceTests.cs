using Renova.Core.Domain;
using Renova.Core.Models;
using Renova.Core.Serialization;

namespace Renova.Core.Tests;

public class PaymentEditTests
{
    [Fact]
    public void Editar_pagamento_muda_valor_e_data_e_reordena()
    {
        var data = new RenovaData
        {
            Payments =
            [
                new() { Id = "novo", Date = new DateOnly(2026, 12, 10), Amount = 10 },
                new() { Id = "velho", Date = new DateOnly(2026, 11, 10), Amount = 20 },
            ],
        };

        Assert.True(DataOps.UpdatePayment(data, "velho", new DateOnly(2026, 12, 20), 25.5m));

        Assert.Equal("velho", data.Payments[0].Id);
        Assert.Equal(25.5m, data.Payments[0].Amount);
        Assert.Equal(new DateOnly(2026, 12, 20), data.Payments[0].Date);
    }

    [Fact]
    public void Editar_pagamento_recusa_valor_negativo_e_id_inexistente()
    {
        var data = new RenovaData { Payments = [new() { Id = "p", Date = new DateOnly(2026, 12, 1), Amount = 10 }] };
        Assert.False(DataOps.UpdatePayment(data, "p", new DateOnly(2026, 12, 1), -1));
        Assert.False(DataOps.UpdatePayment(data, "x", new DateOnly(2026, 12, 1), 1));
        Assert.Equal(10m, data.Payments[0].Amount);
    }
}

public class PriceHistoryTests
{
    private static readonly DateOnly Today = new(2027, 1, 5);

    [Fact]
    public void Mudar_o_valor_registra_reajuste()
    {
        var antes = new Item { Id = "nf", Amount = 39.90m, Currency = "BRL" };
        var depois = antes.Clone();
        depois.Amount = 44.90m;

        DataOps.RecordPriceChange(antes, depois, Today);

        var c = Assert.Single(depois.PriceHistory);
        Assert.Equal(39.90m, c.FromAmount);
        Assert.Equal(44.90m, c.ToAmount);
        Assert.Equal(Today, c.Date);
        Assert.Equal(12.5m, c.Percent);
        Assert.Empty(antes.PriceHistory); // o clone não compartilha a lista
    }

    [Fact]
    public void Sem_mudanca_de_valor_nao_registra_e_item_novo_tambem_nao()
    {
        var antes = new Item { Id = "a", Amount = 10, Currency = "BRL" };
        var depois = antes.Clone();
        depois.Name = "outro nome";

        DataOps.RecordPriceChange(antes, depois, Today);
        DataOps.RecordPriceChange(null, depois, Today);

        Assert.Empty(depois.PriceHistory);
    }

    [Fact]
    public void Troca_de_moeda_registra_sem_percentual()
    {
        var antes = new Item { Id = "a", Amount = 4, Currency = "USD" };
        var depois = antes.Clone();
        depois.Amount = 22;
        depois.Currency = "BRL";

        DataOps.RecordPriceChange(antes, depois, Today);

        Assert.Null(Assert.Single(depois.PriceHistory).Percent);
    }

    [Fact]
    public void Historico_de_preco_vai_e_volta_no_json()
    {
        var item = new Item { Id = "nf", Name = "Netflix", Amount = 44.90m, NextDue = Today };
        item.PriceHistory.Add(new PriceChange { Date = Today, FromAmount = 39.90m, ToAmount = 44.90m });

        var back = DataSerializer.Parse(DataSerializer.Serialize(new RenovaData { Items = [item] })).Data!;

        var c = Assert.Single(back.Items[0].PriceHistory);
        Assert.Equal(39.90m, c.FromAmount);
        Assert.Equal(Today, c.Date);
    }
    private static Item Edit(Item item, decimal amount, DateOnly day)
    {
        var next = item.Clone();
        next.Amount = amount;
        DataOps.RecordPriceChange(item, next, day);
        return next;
    }

    [Fact]
    public void Corrigir_o_valor_no_mesmo_dia_nao_vira_reajuste()
    {
        var item = new Item { Id = "yt", Amount = 53.90m, Currency = "BRL" };

        var final = Edit(Edit(item, 63.90m, Today), 53.90m, Today);

        Assert.Empty(final.PriceHistory);
    }

    [Fact]
    public void Varias_edicoes_no_mesmo_dia_viram_um_reajuste_so()
    {
        var item = new Item { Id = "nf", Amount = 39.90m, Currency = "BRL" };

        var final = Edit(Edit(item, 49.90m, Today), 44.90m, Today);

        var c = Assert.Single(final.PriceHistory);
        Assert.Equal(39.90m, c.FromAmount);
        Assert.Equal(44.90m, c.ToAmount);
    }

    [Fact]
    public void Edicoes_em_dias_diferentes_continuam_separadas()
    {
        var item = new Item { Id = "nf", Amount = 39.90m, Currency = "BRL" };

        var final = Edit(Edit(item, 44.90m, Today), 39.90m, Today.AddDays(30));

        Assert.Equal(2, final.PriceHistory.Count);
    }

    [Fact]
    public void Historico_salvo_com_ida_e_volta_no_mesmo_dia_e_limpo_ao_ler()
    {
        var item = new Item { Id = "yt", Name = "Youtube Premium", Amount = 53.90m, NextDue = Today };
        item.PriceHistory.Add(new PriceChange { Date = Today, FromAmount = 53.90m, ToAmount = 63.90m });
        item.PriceHistory.Add(new PriceChange { Date = Today, FromAmount = 63.90m, ToAmount = 53.90m });

        var back = DataSerializer.Parse(DataSerializer.Serialize(new RenovaData { Items = [item] })).Data!;

        Assert.Empty(back.Items[0].PriceHistory);
    }
}
