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
            Items = [.. items.Values],
            Payments = [.. payments.Values.OrderByDescending(p => p.Date)],
        };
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
        Item Make(string name, string provider, Category cat, decimal amount, string currency, Cycle cycle, int inDays, bool auto = true, string url = "") => new()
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
                Make("VPS · produção", "Hetzner Cloud", Category.Servidor, 4.51m, "EUR", Cycle.Monthly, 4, url: "https://console.hetzner.cloud"),
                Make("meudominio.com.br", "Registro.br", Category.Dominio, 40m, "BRL", Cycle.Yearly, 7, auto: false, url: "https://registro.br"),
                Make("E-mail profissional", "Google Workspace", Category.Assinatura, 35m, "BRL", Cycle.Monthly, 11),
                Make("Backups off-site", "Backblaze B2", Category.Armazenamento, 6m, "USD", Cycle.Monthly, 19),
                Make("Copilot", "GitHub", Category.Software, 10m, "USD", Cycle.Monthly, 22),
                Make("portfolio.dev", "Cloudflare Registrar", Category.Dominio, 12.2m, "USD", Cycle.Yearly, 46, auto: false),
            ],
        };
    }
}

public sealed record RemovePaymentResult(bool Found, bool DueDateReverted, Payment? Payment);
