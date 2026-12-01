using Renova.Core.Models;

namespace Renova.Core;

public static class Catalog
{
    public const string BaseCurrency = "BRL";

    public static readonly IReadOnlyList<string> Currencies = ["BRL", "USD", "EUR"];

    public static readonly IReadOnlyList<CycleInfo> Cycles =
    [
        new(Cycle.Monthly, "monthly", "Mensal", "/mês", 1),
        new(Cycle.Bimonthly, "bimonthly", "Bimestral", "/bim", 2),
        new(Cycle.Quarterly, "quarterly", "Trimestral", "/tri", 3),
        new(Cycle.Semiannual, "semiannual", "Semestral", "/sem", 6),
        new(Cycle.Yearly, "yearly", "Anual", "/ano", 12),
        new(Cycle.Biennial, "biennial", "Bienal", "/2 anos", 24),
    ];

    /// <summary>Cores oferecidas ao criar categoria (contraste bom no tema escuro).</summary>
    public static readonly IReadOnlyList<string> CategoryColors =
    [
        "#8B9CFF", "#D4FF3A", "#5EEAD4", "#F5B841", "#F472B6", "#FB923C", "#60A5FA", "#C084FC", "#4ADE80", "#F87171", "#94A3B8", "#6E747E",
    ];

    public static List<CategoryDef> DefaultCategories() =>
    [
        new() { Id = "dominio", Label = "Domínio", Color = "#8B9CFF" },
        new() { Id = "servidor", Label = "Servidor", Color = "#D4FF3A" },
        new() { Id = "armazenamento", Label = "Armazenamento", Color = "#5EEAD4" },
        new() { Id = "assinatura", Label = "Assinatura", Color = "#F5B841" },
        new() { Id = "software", Label = "Software", Color = "#F472B6" },
        new() { Id = "outro", Label = "Outro", Color = "#6E747E" },
    ];

    /// <summary>Categoria de um item; se o id não existir mais, usa o próprio id como nome, em cinza.</summary>
    public static CategoryInfo Resolve(IEnumerable<CategoryDef>? categories, string key)
    {
        var def = categories?.FirstOrDefault(c => string.Equals(c.Id, key, StringComparison.OrdinalIgnoreCase));
        return def is null
            ? new CategoryInfo(key, string.IsNullOrWhiteSpace(key) ? "Sem categoria" : key, "#6E747E")
            : new CategoryInfo(def.Id, def.Label, def.Color);
    }

    /// <summary>Gera um id a partir do nome ("Jogos online" → "jogos-online"), único na lista.</summary>
    public static string NewCategoryId(string label, IEnumerable<CategoryDef> existing)
    {
        var normalized = label.Trim().ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD);
        var chars = normalized
            .Where(ch => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.NonSpacingMark)
            .Select(ch => char.IsLetterOrDigit(ch) ? ch : '-');
        var slug = string.Join('-', new string(chars.ToArray()).Split('-', StringSplitOptions.RemoveEmptyEntries));
        if (slug.Length == 0) slug = "categoria";
        var ids = existing.Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var id = slug;
        for (var n = 2; ids.Contains(id); n++) id = $"{slug}-{n}";
        return id;
    }

    public static CycleInfo Of(Cycle cycle) => Cycles.First(c => c.Cycle == cycle);

    public static Cycle? ParseCycle(string? key) =>
        Cycles.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase))?.Cycle;

    public static string ParseCurrency(string? code)
    {
        var upper = code?.Trim().ToUpperInvariant();
        return upper is not null && Currencies.Contains(upper) ? upper : BaseCurrency;
    }
}
