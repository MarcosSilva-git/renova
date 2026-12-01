using System.Text.Json.Serialization;

namespace Renova.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter<Cycle>))]
public enum Cycle
{
    [JsonStringEnumMemberName("monthly")] Monthly,
    [JsonStringEnumMemberName("bimonthly")] Bimonthly,
    [JsonStringEnumMemberName("quarterly")] Quarterly,
    [JsonStringEnumMemberName("semiannual")] Semiannual,
    [JsonStringEnumMemberName("yearly")] Yearly,
    [JsonStringEnumMemberName("biennial")] Biennial,
}


/// <summary>Quem paga o item.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ShareMode>))]
public enum ShareMode
{
    /// <summary>Só eu: o valor inteiro é meu custo.</summary>
    [JsonStringEnumMemberName("mine")] Mine,

    /// <summary>Dividido igualmente entre SplitCount pessoas (contando eu).</summary>
    [JsonStringEnumMemberName("split")] Split,

    /// <summary>Outra pessoa paga (ou me reembolsa): eu só controlo, não é meu custo.</summary>
    [JsonStringEnumMemberName("others")] Others,
}

public enum Urgency { Overdue, Critical, Soon, Ok }

public sealed class Item
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Provider { get; set; } = "";
    /// <summary>Id da categoria (ver RenovaData.Categories), ex.: "dominio".</summary>
    public string Category { get; set; } = "assinatura";
    public decimal Amount { get; set; }
    public string Currency { get; set; } = Catalog.BaseCurrency;
    public Cycle Cycle { get; set; } = Cycle.Monthly;
    public DateOnly NextDue { get; set; }
    public bool AutoRenew { get; set; }
    public string PaymentUrl { get; set; } = "";
    public string Notes { get; set; } = "";

    /// <summary>Arquivado: some do painel e dos totais, mas mantém o histórico.</summary>
    public bool Archived { get; set; }

    public ShareMode Share { get; set; } = ShareMode.Mine;

    /// <summary>Total de pessoas na divisão, contando eu (só para Split; mínimo 2).</summary>
    public int SplitCount { get; set; } = 2;

    /// <summary>Com quem divido ou quem paga (texto livre, ex.: "Heloísa").</summary>
    public string SharedWith { get; set; } = "";

    /// <summary>Reajustes de preço, do mais antigo ao mais recente.</summary>
    public List<PriceChange> PriceHistory { get; set; } = [];

    /// <summary>Fração do valor que é meu custo: 1, 1/N ou 0.</summary>
    [JsonIgnore]
    public decimal MyShare => Share switch
    {
        ShareMode.Split => 1m / Math.Max(2, SplitCount),
        ShareMode.Others => 0m,
        _ => 1m,
    };

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public Item Clone()
    {
        var copy = (Item)MemberwiseClone();
        copy.PriceHistory = [.. PriceHistory];
        return copy;
    }
}

/// <summary>Um reajuste: o valor passou de From para To nesta data.</summary>
public sealed class PriceChange
{
    public DateOnly Date { get; set; }
    public decimal FromAmount { get; set; }
    public string FromCurrency { get; set; } = Catalog.BaseCurrency;
    public decimal ToAmount { get; set; }
    public string ToCurrency { get; set; } = Catalog.BaseCurrency;

    /// <summary>Variação percentual, quando a moeda não mudou.</summary>
    [JsonIgnore]
    public decimal? Percent => FromCurrency == ToCurrency && FromAmount > 0
        ? Math.Round((ToAmount - FromAmount) / FromAmount * 100, 1)
        : null;
}

public sealed class Payment
{
    public string Id { get; set; } = "";
    public string ItemId { get; set; } = "";
    public string ItemName { get; set; } = "";
    public DateOnly Date { get; set; }
    public DateOnly DueDate { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = Catalog.BaseCurrency;

    /// <summary>Fração do pagamento que foi meu custo (1 = tudo meu; registrada na hora do pagamento).</summary>
    public decimal MyShare { get; set; } = 1m;
}

public sealed class Settings
{
    public string BaseCurrency { get; set; } = Catalog.BaseCurrency;

    /// <summary>Valor de 1 unidade de cada moeda em reais.</summary>
    public Dictionary<string, decimal> Rates { get; set; } = new() { ["USD"] = 5.4m, ["EUR"] = 6.2m };

    /// <summary>Data da cotação usada (para atualizar automaticamente uma vez por dia).</summary>
    public DateOnly? RatesUpdatedAt { get; set; }
}

public sealed class RenovaData
{
    public const int SchemaVersion = 1;

    public string App { get; set; } = "renova";
    public int Version { get; set; } = SchemaVersion;
    public DateTimeOffset? UpdatedAt { get; set; }
    public Settings Settings { get; set; } = new();

    /// <summary>Categorias do usuário. Começa com as padrão; dá para criar e excluir (se não estiver em uso).</summary>
    public List<CategoryDef> Categories { get; set; } = Catalog.DefaultCategories();

    public List<Item> Items { get; set; } = [];
    public List<Payment> Payments { get; set; } = [];

    public static RenovaData Empty() => new();
}

public sealed record CycleInfo(Cycle Cycle, string Key, string Label, string Suffix, int Months);

/// <summary>Categoria guardada nos dados do usuário.</summary>
public sealed class CategoryDef
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string Color { get; set; } = "#6E747E";
}

public sealed record CategoryInfo(string Key, string Label, string Color);

/// <summary>Item com os valores calculados para a data de hoje.</summary>
public sealed record DerivedItem(
    Item Item,
    CycleInfo CycleInfo,
    CategoryInfo CategoryInfo,
    int Days,
    Urgency Urgency,
    decimal? MonthlyBase,
    int Progress)
{
    /// <summary>Minha parte do custo mensal (em reais).</summary>
    public decimal? MyMonthly => MonthlyBase * Item.MyShare;

    public string UrgencyClass => "u-" + Urgency.ToString().ToLowerInvariant();
}

public sealed record MonthlySpend(DateOnly Month, decimal Total);

/// <summary>Mês corrente: quanto ainda falta pagar (vence até o fim do mês, inclusive atrasados) e quanto já foi pago.</summary>
/// <param name="Remaining">Minha parte do que ainda vence neste mês (valor da cobrança, em reais).</param>
/// <param name="Count">Quantos itens compõem o que falta.</param>
/// <param name="Paid">Minha parte do que já paguei neste mês.</param>
public sealed record MonthToPay(DateOnly Month, decimal Remaining, int Count, decimal Paid, bool MissingRate);

/// <param name="Monthly">Meu custo mensal (só a minha parte).</param>
/// <param name="FullMonthly">Valor mensal de todos os itens, incluindo a parte dos outros.</param>
public sealed record Summary(int Count, decimal Monthly, decimal FullMonthly, bool MissingRate, int Within30, int Critical)
{
    public decimal Yearly => Monthly * 12;
    public decimal OthersMonthly => FullMonthly - Monthly;
}
