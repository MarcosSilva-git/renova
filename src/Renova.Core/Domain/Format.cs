using System.Globalization;

namespace Renova.Core.Domain;

/// <summary>
/// Formatação pt-BR feita à mão: o app roda com InvariantGlobalization para não baixar os dados de ICU.
/// </summary>
public static class Format
{
    private static readonly string[] Months = ["jan", "fev", "mar", "abr", "mai", "jun", "jul", "ago", "set", "out", "nov", "dez"];

    public static string Symbol(string currency) => currency switch
    {
        "BRL" => "R$",
        "USD" => "US$",
        "EUR" => "€",
        _ => currency,
    };

    /// <summary>12345.6 → "R$ 12.345,60".</summary>
    public static string Money(decimal value, string currency = Catalog.BaseCurrency, int digits = 2)
    {
        var negative = value < 0;
        var rounded = Math.Round(Math.Abs(value), digits, MidpointRounding.AwayFromZero);
        var pattern = digits == 0 ? "#,0" : "#,0." + new string('0', digits);
        var invariant = rounded.ToString(pattern, CultureInfo.InvariantCulture);
        var ptBr = invariant.Replace(',', '\u0001').Replace('.', ',').Replace('\u0001', '.');
        return $"{(negative ? "-" : "")}{Symbol(currency)} {ptBr}";
    }

    /// <summary>"05 dez" no ano corrente, "05 dez 2027" em outro ano.</summary>
    public static string ShortDate(DateOnly date, DateOnly today)
    {
        var text = $"{date.Day:00} {Months[date.Month - 1]}";
        return date.Year == today.Year ? text : $"{text} {date.Year}";
    }

    public static string DaysLabel(int days) => days switch
    {
        -1 => "vencido há 1 dia",
        < 0 => $"vencido há {-days} dias",
        0 => "vence hoje",
        1 => "1 dia",
        _ => $"{days} dias",
    };

    /// <summary>12.5 → "+12,5%"; -3 → "−3%".</summary>
    public static string Percent(decimal value)
    {
        var text = Math.Abs(value).ToString("0.#", CultureInfo.InvariantCulture).Replace('.', ',');
        return (value > 0 ? "+" : value < 0 ? "−" : "") + text + "%";
    }

    /// <summary>Descrição curta de um reajuste: "R$ 39,90 → R$ 44,90 (+12,5%)".</summary>
    public static string PriceChange(Models.PriceChange c) =>
        $"{Money(c.FromAmount, c.FromCurrency)} → {Money(c.ToAmount, c.ToCurrency)}" + (c.Percent is { } p ? $" ({Percent(p)})" : "");

    /// <summary>Número com ponto decimal, para usar em CSS (left: 12.5%).</summary>
    public static string Css(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
