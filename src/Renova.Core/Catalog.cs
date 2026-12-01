using Renova.Core.Models;

namespace Renova.Core;

public static class Catalog
{
    public const string BaseCurrency = "BRL";

    public static readonly IReadOnlyList<string> Currencies = ["BRL", "USD", "EUR"];

    public static readonly IReadOnlyList<CycleInfo> Cycles =
    [
        new(Cycle.Monthly, "monthly", "Mensal", "/mês", 1),
        new(Cycle.Quarterly, "quarterly", "Trimestral", "/tri", 3),
        new(Cycle.Semiannual, "semiannual", "Semestral", "/sem", 6),
        new(Cycle.Yearly, "yearly", "Anual", "/ano", 12),
        new(Cycle.Biennial, "biennial", "Bienal", "/2 anos", 24),
    ];

    public static readonly IReadOnlyList<CategoryInfo> Categories =
    [
        new(Category.Dominio, "dominio", "Domínio", "#8B9CFF"),
        new(Category.Servidor, "servidor", "Servidor", "#D4FF3A"),
        new(Category.Armazenamento, "armazenamento", "Armazenamento", "#5EEAD4"),
        new(Category.Assinatura, "assinatura", "Assinatura", "#F5B841"),
        new(Category.Software, "software", "Software", "#F472B6"),
        new(Category.Outro, "outro", "Outro", "#6E747E"),
    ];

    public static CycleInfo Of(Cycle cycle) => Cycles.First(c => c.Cycle == cycle);

    public static CategoryInfo Of(Category category) => Categories.First(c => c.Category == category);

    public static Cycle? ParseCycle(string? key) =>
        Cycles.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase))?.Cycle;

    public static Category? ParseCategory(string? key) =>
        Categories.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase))?.Category;

    public static string ParseCurrency(string? code)
    {
        var upper = code?.Trim().ToUpperInvariant();
        return upper is not null && Currencies.Contains(upper) ? upper : BaseCurrency;
    }
}
