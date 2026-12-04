using Renova.Core.Models;
using Renova.Core.Serialization;

namespace Renova.Core.Domain;

public static class DataOps
{
    /// <summary>Une dois conjuntos por id. Em conflito, vence o item editado por último.</summary>
    public static RenovaData Merge(RenovaData current, RenovaData incoming)
    {
        var items = new Dictionary<string, Item>();
        foreach (var it in current.Items) items[it.Id] = it;
        foreach (var it in incoming.Items)
        {
            if (!items.TryGetValue(it.Id, out var mine) || it.UpdatedAt > mine.UpdatedAt) items[it.Id] = it;
        }

        var payments = new Dictionary<string, Payment>();
        foreach (var p in current.Payments.Concat(incoming.Payments)) payments.TryAdd(p.Id, p);

        var incomingNewer = (incoming.UpdatedAt ?? DateTimeOffset.MinValue) > (current.UpdatedAt ?? DateTimeOffset.MinValue);
        return new RenovaData
        {
            UpdatedAt = current.UpdatedAt,
            Settings = incomingNewer ? incoming.Settings : current.Settings,
            Categories = MergeCategories(current.Categories, incoming.Categories, incomingNewer),
            Items = [.. items.Values],
            Payments = [.. payments.Values.OrderByDescending(p => p.Date)],
        };
    }

    /// <summary>Junta as categorias por id; nomes/cores do lado mais recente.</summary>
    private static List<CategoryDef> MergeCategories(List<CategoryDef> current, List<CategoryDef> incoming, bool incomingNewer)
    {
        var (first, second) = incomingNewer ? (incoming, current) : (current, incoming);
        var result = new List<CategoryDef>(first);
        foreach (var c in second)
            if (!result.Any(r => string.Equals(r.Id, c.Id, StringComparison.OrdinalIgnoreCase))) result.Add(c);
        return result;
    }

    /// <summary>Cria uma categoria. Devolve a categoria criada ou null se o nome for inválido/repetido.</summary>
    public static CategoryDef? AddCategory(RenovaData data, string label, string color)
    {
        label = label.Trim();
        if (label.Length is 0 or > 30) return null;
        if (data.Categories.Any(c => string.Equals(c.Label, label, StringComparison.CurrentCultureIgnoreCase))) return null;
        var def = new CategoryDef { Id = Catalog.NewCategoryId(label, data.Categories), Label = label, Color = color };
        data.Categories.Add(def);
        return def;
    }

    /// <summary>Quantos itens (ativos ou arquivados) usam a categoria.</summary>
    public static int CategoryUsage(RenovaData data, string id) =>
        data.Items.Count(i => string.Equals(i.Category, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Exclui a categoria se nenhum item usar. Devolve true se excluiu.</summary>
    public static bool RemoveCategory(RenovaData data, string id)
    {
        if (CategoryUsage(data, id) > 0) return false;
        return data.Categories.RemoveAll(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;
    }

    /// <summary>Altera valor e data de um pagamento do histórico. Devolve false se não achar ou se o valor for inválido.</summary>
    public static bool UpdatePayment(RenovaData data, string paymentId, DateOnly date, decimal amount)
    {
        var payment = data.Payments.Find(p => p.Id == paymentId);
        if (payment is null || amount < 0) return false;
        payment.Date = date;
        payment.Amount = amount;
        data.Payments.Sort((a, b) => b.Date.CompareTo(a.Date));
        return true;
    }

    /// <summary>
    /// Ao salvar um item editado: se o valor ou a moeda mudou, registra o reajuste no histórico de preço do item novo.
    /// </summary>
    public static void RecordPriceChange(Item? previous, Item updated, DateOnly today)
    {
        if (previous is null) return;
        if (previous.Amount == updated.Amount && previous.Currency == updated.Currency) return;
        updated.PriceHistory = CompactPriceHistory(
        [
            .. previous.PriceHistory,
            new PriceChange
            {
                Date = today,
                FromAmount = previous.Amount,
                FromCurrency = previous.Currency,
                ToAmount = updated.Amount,
                ToCurrency = updated.Currency,
            },
        ]);
    }

    /// <summary>
    /// Junta as edições de valor do mesmo dia num reajuste só (do valor do início do dia ao do fim)
    /// e descarta o dia em que o valor voltou ao que era: corrigir um erro de digitação não é reajuste.
    /// Espera a lista em ordem de data (e, no mesmo dia, na ordem em que as edições aconteceram).
    /// </summary>
    public static List<PriceChange> CompactPriceHistory(IEnumerable<PriceChange> history)
    {
        var result = new List<PriceChange>();
        foreach (var change in history)
        {
            if (result.Count > 0 && result[^1].Date == change.Date)
            {
                var first = result[^1];
                result[^1] = new PriceChange
                {
                    Date = change.Date,
                    FromAmount = first.FromAmount,
                    FromCurrency = first.FromCurrency,
                    ToAmount = change.ToAmount,
                    ToCurrency = change.ToCurrency,
                };
            }
            else
            {
                result.Add(change);
            }
        }
        result.RemoveAll(c => c.FromAmount == c.ToAmount && c.FromCurrency == c.ToCurrency);
        return result;
    }

    /// <summary>
    /// Exclui um pagamento. Se ele foi o que avançou o vencimento atual do item
    /// (vencimento atual = vencimento pago + 1 ciclo), volta o item para aquele vencimento.
    /// </summary>
    public static RemovePaymentResult RemovePayment(RenovaData data, string paymentId)
    {
        var payment = data.Payments.Find(p => p.Id == paymentId);
        if (payment is null) return new RemovePaymentResult(false, false, null);

        data.Payments.Remove(payment);
        var item = data.Items.Find(i => i.Id == payment.ItemId);
        if (item is null || item.NextDue != Rules.NextDue(payment.DueDate, item.Cycle))
            return new RemovePaymentResult(true, false, payment);

        item.NextDue = payment.DueDate;
        item.UpdatedAt = DateTimeOffset.UtcNow;
        return new RemovePaymentResult(true, true, payment);
    }

    public static RenovaData Sample(DateOnly today)
    {
        var now = DateTimeOffset.UtcNow;
        Item Make(string name, string provider, string cat, decimal amount, string currency, Cycle cycle, int inDays, bool auto = true, string url = "") => new()
        {
            Id = DataSerializer.NewId(),
            Name = name,
            Provider = provider,
            Category = cat,
            Amount = amount,
            Currency = currency,
            Cycle = cycle,
            NextDue = today.AddDays(inDays),
            AutoRenew = auto,
            PaymentUrl = url,
            CreatedAt = now,
            UpdatedAt = now,
        };

        return new RenovaData
        {
            UpdatedAt = now,
            Items =
            [
                Make("VPS · produção", "Hetzner Cloud", "servidor", 4.51m, "EUR", Cycle.Monthly, 4, url: "https://console.hetzner.cloud"),
                Make("meudominio.com.br", "Registro.br", "dominio", 40m, "BRL", Cycle.Yearly, 7, auto: false, url: "https://registro.br"),
                Make("E-mail profissional", "Google Workspace", "assinatura", 35m, "BRL", Cycle.Monthly, 11),
                Make("Backups off-site", "Backblaze B2", "armazenamento", 6m, "USD", Cycle.Monthly, 19),
                Make("Copilot", "GitHub", "software", 10m, "USD", Cycle.Monthly, 22),
                Make("portfolio.dev", "Cloudflare Registrar", "dominio", 12.2m, "USD", Cycle.Yearly, 46, auto: false),
            ],
        };
    }
}

public sealed record RemovePaymentResult(bool Found, bool DueDateReverted, Payment? Payment);
