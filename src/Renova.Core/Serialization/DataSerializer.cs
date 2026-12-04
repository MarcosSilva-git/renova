using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Renova.Core.Domain;
using Renova.Core.Models;

namespace Renova.Core.Serialization;

// ---------- formato "cru" do arquivo: tudo opcional, para validar com mensagens claras ----------

public sealed class RawData
{
    public string? App { get; set; }
    public int? Version { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public RawSettings? Settings { get; set; }
    public List<RawCategory?>? Categories { get; set; }
    public List<RawItem?>? Items { get; set; }
    public List<RawPayment?>? Payments { get; set; }
}

public sealed class RawSettings
{
    public Dictionary<string, decimal>? Rates { get; set; }
    public string? RatesUpdatedAt { get; set; }
}

public sealed class RawCategory
{
    public string? Id { get; set; }
    public string? Label { get; set; }
    public string? Color { get; set; }
}

public sealed class RawItem
{
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? Provider { get; set; }
    public string? Category { get; set; }
    public decimal? Amount { get; set; }
    public string? Currency { get; set; }
    public string? Cycle { get; set; }
    public string? NextDue { get; set; }
    public bool? AutoRenew { get; set; }
    public string? PaymentUrl { get; set; }
    public string? Notes { get; set; }
    public bool? Archived { get; set; }
    public string? Share { get; set; }
    public int? SplitCount { get; set; }
    public string? SharedWith { get; set; }
    public List<RawPriceChange?>? PriceHistory { get; set; }
    public DateTimeOffset? CreatedAt { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
}

public sealed class RawPriceChange
{
    public string? Date { get; set; }
    public decimal? FromAmount { get; set; }
    public string? FromCurrency { get; set; }
    public decimal? ToAmount { get; set; }
    public string? ToCurrency { get; set; }
}

public sealed class RawPayment
{
    public string? Id { get; set; }
    public string? ItemId { get; set; }
    public string? ItemName { get; set; }
    public string? Date { get; set; }
    public string? DueDate { get; set; }
    public decimal? Amount { get; set; }
    public string? Currency { get; set; }
    public decimal? MyShare { get; set; }
}

// Source generation: funciona com o trimming do Blazor WebAssembly sem reflexão.
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, WriteIndented = true)]
[JsonSerializable(typeof(RenovaData))]
[JsonSerializable(typeof(RawData))]
public partial class RenovaJsonContext : JsonSerializerContext
{
}

public sealed record ImportResult(bool Ok, RenovaData? Data, IReadOnlyList<string> Errors)
{
    public static ImportResult Fail(params string[] errors) => new(false, null, errors);
}

public static class DataSerializer
{
    public static string Serialize(RenovaData data) =>
        JsonSerializer.Serialize(data, RenovaJsonContext.Default.RenovaData);

    public static string NewId() => Guid.NewGuid().ToString();

    /// <summary>Lê, valida e normaliza um JSON (arquivo importado ou localStorage).</summary>
    public static ImportResult Parse(string json)
    {
        RawData? raw;
        try
        {
            raw = JsonSerializer.Deserialize(json, RenovaJsonContext.Default.RawData);
        }
        catch (JsonException)
        {
            return ImportResult.Fail("Não foi possível ler o arquivo: JSON inválido ou com campos em formato errado.");
        }

        if (raw is null) return ImportResult.Fail("O arquivo não contém um objeto JSON.");

        var errors = new List<string>();
        if (raw.Version is null) errors.Add("Campo \"version\" ausente.");
        else if (raw.Version > RenovaData.SchemaVersion)
            errors.Add($"Arquivo de uma versão mais nova ({raw.Version}) do que este app ({RenovaData.SchemaVersion}).");
        if (raw.Items is null) errors.Add("Campo \"items\" deve ser uma lista.");
        if (errors.Count > 0) return new ImportResult(false, null, errors);

        var now = DateTimeOffset.UtcNow;
        var data = RenovaData.Empty();
        data.UpdatedAt = raw.UpdatedAt;

        for (var i = 0; i < raw.Items!.Count; i++)
        {
            var it = raw.Items[i];
            if (it is null)
            {
                errors.Add($"Item {i + 1}: formato inválido.");
                continue;
            }

            var where = string.IsNullOrWhiteSpace(it.Name) ? $"Item {i + 1}" : $"Item {i + 1} (\"{it.Name}\")";
            if (string.IsNullOrWhiteSpace(it.Name)) errors.Add($"{where}: sem nome.");
            if (it.Amount is null || it.Amount < 0) errors.Add($"{where}: valor inválido.");
            if (!TryParseDate(it.NextDue, out var nextDue)) errors.Add($"{where}: data de vencimento inválida.");

            data.Items.Add(new Item
            {
                Id = string.IsNullOrWhiteSpace(it.Id) ? NewId() : it.Id,
                Name = it.Name?.Trim() ?? "",
                Provider = it.Provider?.Trim() ?? "",
                Category = string.IsNullOrWhiteSpace(it.Category) ? "outro" : it.Category.Trim().ToLowerInvariant(),
                Amount = it.Amount ?? 0,
                Currency = Catalog.ParseCurrency(it.Currency),
                Cycle = Catalog.ParseCycle(it.Cycle) ?? Cycle.Monthly,
                NextDue = nextDue,
                AutoRenew = it.AutoRenew ?? false,
                PaymentUrl = Urls.Safe(it.PaymentUrl),
                Notes = it.Notes ?? "",
                Archived = it.Archived ?? false,
                Share = it.Share switch { "split" => ShareMode.Split, "others" => ShareMode.Others, _ => ShareMode.Mine },
                SplitCount = Math.Clamp(it.SplitCount ?? 2, 2, 99),
                SharedWith = it.SharedWith?.Trim() ?? "",
                PriceHistory = DataOps.CompactPriceHistory((it.PriceHistory ?? [])
                    .Where(c => c is not null && c.FromAmount is not null && c.ToAmount is not null && TryParseDate(c.Date, out _))
                    .Select(c =>
                    {
                        TryParseDate(c!.Date, out var date);
                        return new PriceChange
                        {
                            Date = date,
                            FromAmount = c.FromAmount!.Value,
                            FromCurrency = Catalog.ParseCurrency(c.FromCurrency),
                            ToAmount = c.ToAmount!.Value,
                            ToCurrency = Catalog.ParseCurrency(c.ToCurrency),
                        };
                    })
                    .OrderBy(c => c.Date)),
                CreatedAt = it.CreatedAt ?? now,
                UpdatedAt = it.UpdatedAt ?? now,
            });
        }

        if (errors.Count > 0) return new ImportResult(false, null, errors);

        foreach (var p in raw.Payments ?? [])
        {
            if (p is null || p.Amount is null || !TryParseDate(p.Date, out var date)) continue;
            data.Payments.Add(new Payment
            {
                Id = string.IsNullOrWhiteSpace(p.Id) ? NewId() : p.Id,
                ItemId = p.ItemId ?? "",
                ItemName = p.ItemName ?? "",
                Date = date,
                DueDate = TryParseDate(p.DueDate, out var due) ? due : date,
                Amount = p.Amount.Value,
                Currency = Catalog.ParseCurrency(p.Currency),
                MyShare = p.MyShare is { } ms && ms >= 0 && ms <= 1 ? ms : 1m,
            });
        }

        foreach (var (code, rate) in raw.Settings?.Rates ?? new Dictionary<string, decimal>())
        {
            var upper = code.ToUpperInvariant();
            if (upper != Catalog.BaseCurrency && Catalog.Currencies.Contains(upper) && rate > 0)
                data.Settings.Rates[upper] = rate;
        }

        // categorias: as do arquivo (se houver) e qualquer uma usada por item mas ausente da lista
        if (raw.Categories is { Count: > 0 })
        {
            data.Categories = raw.Categories
                .Where(c => c is not null && !string.IsNullOrWhiteSpace(c.Id) && !string.IsNullOrWhiteSpace(c.Label))
                .GroupBy(c => c!.Id!.Trim().ToLowerInvariant())
                .Select(g => new CategoryDef
                {
                    Id = g.Key,
                    Label = g.First()!.Label!.Trim(),
                    Color = IsHexColor(g.First()!.Color) ? g.First()!.Color!.Trim() : "#6E747E",
                })
                .ToList();
        }
        foreach (var key in data.Items.Select(i => i.Category).Distinct())
        {
            if (!data.Categories.Any(c => c.Id == key))
            {
                var label = Catalog.DefaultCategories().FirstOrDefault(c => c.Id == key)?.Label ?? key;
                var color = Catalog.DefaultCategories().FirstOrDefault(c => c.Id == key)?.Color ?? "#6E747E";
                data.Categories.Add(new CategoryDef { Id = key, Label = label, Color = color });
            }
        }

        if (TryParseDate(raw.Settings?.RatesUpdatedAt, out var ratesDate)) data.Settings.RatesUpdatedAt = ratesDate;

        return new ImportResult(true, data, []);
    }

    private static bool IsHexColor(string? value) =>
        value is not null && System.Text.RegularExpressions.Regex.IsMatch(value.Trim(), "^#[0-9a-fA-F]{6}$");

    private static bool TryParseDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
}

public static class Urls
{
    /// <summary>Só aceita links http(s); qualquer outra coisa (ex.: javascript:) vira vazio.</summary>
    public static string Safe(string? url)
    {
        var trimmed = url?.Trim() ?? "";
        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? trimmed
            : "";
    }

    /// <summary>
    /// Foto de perfil do Google (https://*.googleusercontent.com) ou vazio. Os pedidos de acesso são
    /// escritos por quem pede; sem isso, qualquer endereço viraria uma imagem carregada no navegador do admin.
    /// </summary>
    public static string GooglePhoto(string? url)
    {
        var trimmed = url?.Trim() ?? "";
        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && uri.Host.EndsWith(".googleusercontent.com", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : "";
    }
}
