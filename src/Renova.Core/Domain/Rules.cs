using Renova.Core.Models;

namespace Renova.Core.Domain;

/// <summary>Regras puras de vencimento e custo. Tudo recebe "hoje" para ser testável.</summary>
public static class Rules
{
    private const double AverageMonthDays = 30.44;

    public static DateOnly Today() => DateOnly.FromDateTime(DateTime.Now);

    public static int DaysUntil(DateOnly due, DateOnly today) => due.DayNumber - today.DayNumber;

    /// <summary>Avança um ciclo. DateOnly.AddMonths já ajusta o fim do mês (31/jan + 1 = 28 ou 29/fev).</summary>
    public static DateOnly NextDue(DateOnly due, Cycle cycle) => due.AddMonths(Catalog.Of(cycle).Months);

    public static Urgency UrgencyFor(int days) => days switch
    {
        < 0 => Urgency.Overdue,
        <= 7 => Urgency.Critical,
        <= 30 => Urgency.Soon,
        _ => Urgency.Ok,
    };

    /// <summary>Quanto vale 1 unidade da moeda em reais; null se não houver cotação.</summary>
    public static decimal? RateFor(string currency, Settings settings)
    {
        if (currency == Catalog.BaseCurrency) return 1m;
        return settings.Rates.TryGetValue(currency, out var rate) && rate > 0 ? rate : null;
    }

    public static DerivedItem Derive(Item item, Settings settings, DateOnly today, IEnumerable<CategoryDef>? categories = null)
    {
        var cycle = Catalog.Of(item.Cycle);
        var days = DaysUntil(item.NextDue, today);
        var rate = RateFor(item.Currency, settings);
        var progress = (int)Math.Round((1 - days / (cycle.Months * AverageMonthDays)) * 100);
        return new DerivedItem(
            item,
            cycle,
            Catalog.Resolve(categories ?? Catalog.DefaultCategories(), item.Category),
            days,
            UrgencyFor(days),
            rate is null ? null : item.Amount * rate.Value / cycle.Months,
            Math.Clamp(progress, 0, 100));
    }

    /// <summary>Itens ativos (não arquivados), do vencimento mais próximo ao mais distante.</summary>
    public static List<DerivedItem> DeriveAll(RenovaData data, DateOnly today) =>
        data.Items
            .Where(i => !i.Archived)
            .Select(i => Derive(i, data.Settings, today, data.Categories))
            .OrderBy(d => d.Days)
            .ThenBy(d => d.Item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    public static List<DerivedItem> DeriveArchived(RenovaData data, DateOnly today) =>
        data.Items
            .Where(i => i.Archived)
            .Select(i => Derive(i, data.Settings, today, data.Categories))
            .OrderBy(d => d.Item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <summary>Meu gasto por mês (só a minha parte, em reais, com as cotações atuais) nos últimos <paramref name="months"/> meses.</summary>
    public static List<MonthlySpend> SpendByMonth(RenovaData data, DateOnly today, int months = 12)
    {
        var first = new DateOnly(today.Year, today.Month, 1).AddMonths(-(months - 1));
        var result = new List<MonthlySpend>(months);
        for (var i = 0; i < months; i++)
        {
            var start = first.AddMonths(i);
            var end = start.AddMonths(1);
            var total = data.Payments
                .Where(p => p.Date >= start && p.Date < end)
                .Sum(p => p.Amount * p.MyShare * (RateFor(p.Currency, data.Settings) ?? 0));
            result.Add(new MonthlySpend(start, total));
        }
        return result;
    }

    /// <summary>
    /// O que falta pagar no mês de hoje: itens ativos com vencimento até o último dia do mês (atrasados incluídos),
    /// pelo valor da cobrança (não o equivalente mensal), só a minha parte, convertido para reais.
    /// </summary>
    public static MonthToPay ToPayThisMonth(RenovaData data, DateOnly today)
    {
        var start = new DateOnly(today.Year, today.Month, 1);
        var end = start.AddMonths(1).AddDays(-1);

        var due = data.Items
            .Where(i => !i.Archived && i.NextDue <= end && i.MyShare > 0)
            .ToList();
        var missingRate = due.Any(i => RateFor(i.Currency, data.Settings) is null);
        var remaining = due.Sum(i => i.Amount * i.MyShare * (RateFor(i.Currency, data.Settings) ?? 0));
        var paid = data.Payments
            .Where(p => p.Date >= start && p.Date <= end)
            .Sum(p => p.Amount * p.MyShare * (RateFor(p.Currency, data.Settings) ?? 0));

        return new MonthToPay(start, remaining, due.Count, paid, missingRate);
    }

    public static Summary Summarize(IReadOnlyCollection<DerivedItem> items) => new(
        items.Count,
        items.Sum(i => i.MyMonthly ?? 0),
        items.Sum(i => i.MonthlyBase ?? 0),
        items.Any(i => i.MonthlyBase is null),
        items.Count(i => i.Days <= 30),
        items.Count(i => i.Days <= 7));

    /// <summary>Duas letras para o "avatar" do item: iniciais do fornecedor (ou do nome).</summary>
    public static string Monogram(Item item)
    {
        string[] generic = ["cloud", "registrar", "hosting", "inc", "ltda", "br", "com"];
        var source = string.IsNullOrWhiteSpace(item.Provider) ? item.Name : item.Provider;
        var cleaned = new string(source.Select(ch => char.IsLetterOrDigit(ch) ? ch : ' ').ToArray());
        var all = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (all.Length == 0) return "··";
        var words = all.Where(w => !generic.Contains(w.ToLowerInvariant())).ToArray();
        if (words.Length == 0) words = all;
        var text = words.Length > 1 ? $"{words[0][0]}{words[1][0]}" : words[0][..Math.Min(2, words[0].Length)];
        return text.ToUpperInvariant();
    }
}
