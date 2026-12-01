using Renova.Core.Domain;
using Renova.Core.Models;
using Renova.Core.Serialization;

namespace Renova.Core.Tests;

public class ShareTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);

    private static Item Make(string id, decimal amount, ShareMode share, int split = 2) => new()
    {
        Id = id, Name = id, Amount = amount, Currency = "BRL", Cycle = Cycle.Monthly,
        NextDue = Today.AddDays(10), Share = share, SplitCount = split,
    };

    [Fact]
    public void Minha_parte_por_modo()
    {
        Assert.Equal(1m, Make("a", 10, ShareMode.Mine).MyShare);
        Assert.Equal(0.25m, Make("b", 10, ShareMode.Split, 4).MyShare);
        Assert.Equal(0m, Make("c", 10, ShareMode.Others).MyShare);
    }

    [Fact]
    public void Custo_mensal_conta_so_a_minha_parte()
    {
        var data = new RenovaData
        {
            Items =
            [
                Make("vps", 40, ShareMode.Mine),
                Make("youtube", 60, ShareMode.Split, 4),     // minha parte 15
                Make("heloisa", 50, ShareMode.Others),       // 0
            ],
        };

        var summary = Rules.Summarize(Rules.DeriveAll(data, Today));

        Assert.Equal(55m, summary.Monthly);
        Assert.Equal(150m, summary.FullMonthly);
        Assert.Equal(95m, summary.OthersMonthly);
    }

    [Fact]
    public void Gasto_por_mes_usa_a_parte_registrada_no_pagamento()
    {
        var data = new RenovaData
        {
            Payments =
            [
                new() { Id = "1", Date = Today, Amount = 60, MyShare = 0.25m },
                new() { Id = "2", Date = Today, Amount = 50, MyShare = 0m },
                new() { Id = "3", Date = Today, Amount = 40 },
            ],
        };

        Assert.Equal(55m, Rules.SpendByMonth(data, Today)[^1].Total);
    }

    [Fact]
    public void Divisao_vai_e_volta_no_json_e_arquivo_antigo_vira_so_eu()
    {
        var data = new RenovaData
        {
            Items = [Make("yt", 60, ShareMode.Split, 4)],
            Payments = [new() { Id = "p", ItemId = "yt", Date = Today, DueDate = Today, Amount = 60, MyShare = 0.25m }],
        };
        data.Items[0].SharedWith = "família";

        var json = DataSerializer.Serialize(data);
        Assert.Contains("\"share\": \"split\"", json);

        var back = DataSerializer.Parse(json).Data!;
        Assert.Equal(ShareMode.Split, back.Items[0].Share);
        Assert.Equal(4, back.Items[0].SplitCount);
        Assert.Equal("família", back.Items[0].SharedWith);
        Assert.Equal(0.25m, back.Payments[0].MyShare);

        var old = DataSerializer.Parse("""{ "version": 1, "items": [ { "name": "x", "amount": 1, "nextDue": "2026-12-01" } ], "payments": [ { "date": "2026-12-01", "amount": 5 } ] }""").Data!;
        Assert.Equal(ShareMode.Mine, old.Items[0].Share);
        Assert.Equal(1m, old.Payments[0].MyShare);
    }
}
