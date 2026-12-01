using System.Text.Json.Serialization;

namespace Renova.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter<Cycle>))]
public enum Cycle
{
    [JsonStringEnumMemberName("monthly")] Monthly,
    [JsonStringEnumMemberName("quarterly")] Quarterly,
    [JsonStringEnumMemberName("semiannual")] Semiannual,
    [JsonStringEnumMemberName("yearly")] Yearly,
    [JsonStringEnumMemberName("biennial")] Biennial,
}

[JsonConverter(typeof(JsonStringEnumConverter<Category>))]
public enum Category
{
    [JsonStringEnumMemberName("dominio")] Dominio,
    [JsonStringEnumMemberName("servidor")] Servidor,
    [JsonStringEnumMemberName("armazenamento")] Armazenamento,
    [JsonStringEnumMemberName("assinatura")] Assinatura,
    [JsonStringEnumMemberName("software")] Software,
    [JsonStringEnumMemberName("outro")] Outro,
}

public enum Urgency { Overdue, Critical, Soon, Ok }

public sealed class Item
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Provider { get; set; } = "";
    public Category Category { get; set; } = Category.Assinatura;
    public decimal Amount { get; set; }
    public string Currency { get; set; } = Catalog.BaseCurrency;
    public Cycle Cycle { get; set; } = Cycle.Monthly;
    public DateOnly NextDue { get; set; }
    public bool AutoRenew { get; set; }
    public string PaymentUrl { get; set; } = "";
    public string Notes { get; set; } = "";

    /// <summary>Arquivado: some do painel e dos totais, mas mantém o histórico.</summary>
    public bool Archived { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public Item Clone() => (Item)MemberwiseClone();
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
    public List<Item> Items { get; set; } = [];
    public List<Payment> Payments { get; set; } = [];

    public static RenovaData Empty() => new();
}

public sealed record CycleInfo(Cycle Cycle, string Key, string Label, string Suffix, int Months);

public sealed record CategoryInfo(Category Category, string Key, string Label, string Color);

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
    public string UrgencyClass => "u-" + Urgency.ToString().ToLowerInvariant();
}

public sealed record MonthlySpend(DateOnly Month, decimal Total);

public sealed record Summary(int Count, decimal Monthly, bool MissingRate, int Within30, int Critical)
{
    public decimal Yearly => Monthly * 12;
}
