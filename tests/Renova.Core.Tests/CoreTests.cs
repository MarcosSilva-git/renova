using System.Globalization;
using Renova.Core;
using Renova.Core.Domain;
using Renova.Core.Models;
using Renova.Core.Serialization;

namespace Renova.Core.Tests;

public class RulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);

    private static DateOnly D(string iso) => DateOnly.ParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("2026-01-15", Cycle.Monthly, "2026-02-15")]
    [InlineData("2026-01-31", Cycle.Monthly, "2026-02-28")]
    [InlineData("2028-01-31", Cycle.Monthly, "2028-02-29")]
    [InlineData("2026-11-30", Cycle.Quarterly, "2027-02-28")]
    [InlineData("2026-12-31", Cycle.Bimonthly, "2027-02-28")]
    [InlineData("2026-12-10", Cycle.Bimonthly, "2027-02-10")]
    [InlineData("2026-12-10", Cycle.Yearly, "2027-12-10")]
    [InlineData("2026-12-10", Cycle.Biennial, "2028-12-10")]
    public void NextDue_avanca_um_ciclo_respeitando_fim_do_mes(string from, Cycle cycle, string expected) =>
        Assert.Equal(D(expected), Rules.NextDue(D(from), cycle));

    [Theory]
    [InlineData(-1, Urgency.Overdue)]
    [InlineData(0, Urgency.Critical)]
    [InlineData(7, Urgency.Critical)]
    [InlineData(8, Urgency.Soon)]
    [InlineData(30, Urgency.Soon)]
    [InlineData(31, Urgency.Ok)]
    public void Urgencia_por_dias(int days, Urgency expected) => Assert.Equal(expected, Rules.UrgencyFor(days));

    [Fact]
    public void Derive_converte_para_reais_por_mes()
    {
        var settings = new Settings { Rates = new() { ["USD"] = 5m, ["EUR"] = 6m } };
        var item = new Item { Name = "x", Amount = 120m, Currency = "USD", Cycle = Cycle.Yearly, NextDue = Today.AddDays(10) };

        var d = Rules.Derive(item, settings, Today);

        Assert.Equal(50m, d.MonthlyBase);
        Assert.Equal(10, d.Days);
        Assert.Equal(Urgency.Soon, d.Urgency);
    }

    [Fact]
    public void Derive_sem_cotacao_deixa_custo_nulo()
    {
        var d = Rules.Derive(new Item { Amount = 1, Currency = "USD", NextDue = Today }, new Settings { Rates = new() }, Today);
        Assert.Null(d.MonthlyBase);
    }

    [Theory]
    [InlineData("Hetzner Cloud", "HE")]
    [InlineData("Registro.br", "RE")]
    [InlineData("Backblaze B2", "BB")]
    [InlineData("Google Workspace", "GW")]
    public void Monograma(string provider, string expected) =>
        Assert.Equal(expected, Rules.Monogram(new Item { Name = "x", Provider = provider }));
}

public class FormatTests
{
    [Theory]
    [InlineData(1234.5, "BRL", 2, "R$ 1.234,50")]
    [InlineData(4.51, "EUR", 2, "€ 4,51")]
    [InlineData(1898, "BRL", 0, "R$ 1.898")]
    [InlineData(10, "USD", 2, "US$ 10,00")]
    public void Dinheiro_em_pt_br(double value, string currency, int digits, string expected) =>
        Assert.Equal(expected, Format.Money((decimal)value, currency, digits));

    [Fact]
    public void Data_curta_mostra_ano_so_quando_diferente()
    {
        var today = new DateOnly(2026, 12, 1);
        Assert.Equal("05 dez", Format.ShortDate(new DateOnly(2026, 12, 5), today));
        Assert.Equal("14 jan 2027", Format.ShortDate(new DateOnly(2027, 1, 14), today));
    }

    [Fact]
    public void Rotulo_de_dias()
    {
        Assert.Equal("vencido há 3 dias", Format.DaysLabel(-3));
        Assert.Equal("vence hoje", Format.DaysLabel(0));
        Assert.Equal("1 dia", Format.DaysLabel(1));
    }
}

public class SerializerTests
{
    [Theory]
    [InlineData("não é json")]
    [InlineData("null")]
    [InlineData("""{ "items": [] }""")]
    [InlineData("""{ "version": 99, "items": [] }""")]
    [InlineData("""{ "version": 1, "items": [ { "name": "a", "amount": 1, "nextDue": "2026-1-1" } ] }""")]
    public void Rejeita_arquivos_invalidos(string json) => Assert.False(DataSerializer.Parse(json).Ok);

    [Fact]
    public void Normaliza_campos_e_bloqueia_links_perigosos()
    {
        const string json = """
            { "version": 1, "items": [
              { "name": "a", "amount": "10", "nextDue": "2026-12-01", "cycle": "??", "category": "???", "paymentUrl": "javascript:alert(1)" }
            ] }
            """;

        var result = DataSerializer.Parse(json);

        Assert.True(result.Ok);
        var it = Assert.Single(result.Data!.Items);
        Assert.Equal(10m, it.Amount);
        Assert.Equal(Cycle.Monthly, it.Cycle);
        Assert.Equal("???", it.Category);
        Assert.Contains(result.Data.Categories, c => c.Id == "???"); // categoria desconhecida é preservada
        Assert.Equal("", it.PaymentUrl);
        Assert.False(string.IsNullOrEmpty(it.Id));
    }

    [Fact]
    public void Ida_e_volta_preserva_o_formato_do_arquivo()
    {
        var data = DataOps.Sample(new DateOnly(2026, 12, 1));
        var json = DataSerializer.Serialize(data);

        Assert.Contains("\"cycle\": \"monthly\"", json);
        Assert.Contains("\"category\": \"servidor\"", json);
        Assert.Contains("\"nextDue\": \"2026-12-05\"", json);

        var back = DataSerializer.Parse(json);
        Assert.True(back.Ok);
        Assert.Equal(data.Items.Count, back.Data!.Items.Count);
        Assert.Equal(data.Items[0].Amount, back.Data.Items[0].Amount);
    }

    [Fact]
    public void Merge_une_por_id_e_fica_com_a_edicao_mais_recente()
    {
        var old = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var recent = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero);
        var a = new RenovaData
        {
            UpdatedAt = old,
            Items = [new() { Id = "1", Name = "velho", UpdatedAt = old }, new() { Id = "2", Name = "só A", UpdatedAt = old }],
            Payments = [new() { Id = "p1" }],
        };
        var b = new RenovaData
        {
            UpdatedAt = recent,
            Items = [new() { Id = "1", Name = "novo", UpdatedAt = recent }, new() { Id = "3", Name = "só B", UpdatedAt = old }],
            Payments = [new() { Id = "p1" }, new() { Id = "p2" }],
        };

        var merged = DataOps.Merge(a, b);

        Assert.Equal(new[] { "novo", "só A", "só B" }, merged.Items.Select(i => i.Name).Order());
        Assert.Equal(2, merged.Payments.Count);
    }
}

public class BimonthlyTests
{
    [Fact]
    public void Bimestral_divide_por_dois_no_custo_mensal_e_vai_e_volta_no_json()
    {
        var today = new DateOnly(2026, 12, 1);
        var item = new Item { Id = "b", Name = "x", Amount = 60, Currency = "BRL", Cycle = Cycle.Bimonthly, NextDue = today.AddDays(30) };

        Assert.Equal(30m, Rules.Derive(item, new Settings(), today).MonthlyBase);

        var json = DataSerializer.Serialize(new RenovaData { Items = [item] });
        Assert.Contains("\"cycle\": \"bimonthly\"", json);
        Assert.Equal(Cycle.Bimonthly, DataSerializer.Parse(json).Data!.Items[0].Cycle);
    }
}

public class MonthToPayTests
{
    [Fact]
    public void Falta_pagar_no_mes_conta_atrasados_e_so_a_minha_parte()
    {
        var today = new DateOnly(2026, 12, 15);
        var data = new RenovaData
        {
            Settings = new Settings { Rates = new() { ["USD"] = 5m } },
            Items =
            [
                new() { Id = "atrasado", Amount = 10, Currency = "BRL", NextDue = new DateOnly(2026, 12, 3) },
                new() { Id = "dominio", Amount = 40, Currency = "BRL", Cycle = Cycle.Yearly, NextDue = new DateOnly(2026, 12, 31) },
                new() { Id = "yt", Amount = 60, Currency = "BRL", NextDue = new DateOnly(2026, 12, 20), Share = ShareMode.Split, SplitCount = 4 },
                new() { Id = "github", Amount = 4, Currency = "USD", NextDue = new DateOnly(2026, 12, 19) },
                new() { Id = "heloisa", Amount = 50, Currency = "BRL", NextDue = new DateOnly(2026, 12, 18), Share = ShareMode.Others },
                new() { Id = "janeiro", Amount = 99, Currency = "BRL", NextDue = new DateOnly(2027, 1, 1) },
                new() { Id = "arquivado", Amount = 99, Currency = "BRL", NextDue = new DateOnly(2026, 12, 20), Archived = true },
            ],
            Payments =
            [
                new() { Id = "p1", Date = new DateOnly(2026, 12, 2), Amount = 100, Currency = "BRL" },
                new() { Id = "p2", Date = new DateOnly(2026, 12, 5), Amount = 60, Currency = "BRL", MyShare = 0.25m },
                new() { Id = "p3", Date = new DateOnly(2026, 11, 30), Amount = 500, Currency = "BRL" },
            ],
        };

        var m = Rules.ToPayThisMonth(data, today);

        Assert.Equal(10 + 40 + 15 + 20, m.Remaining); // atrasado + domínio inteiro + 1/4 do YouTube + US$ 4
        Assert.Equal(4, m.Count);
        Assert.Equal(115m, m.Paid);
        Assert.False(m.MissingRate);
    }
}
