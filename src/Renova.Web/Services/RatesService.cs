using System.Text.Json;

namespace Renova.Web.Services;

public sealed record RatesQuote(decimal Usd, decimal Eur, string Date);

/// <summary>
/// Cotação pública e gratuita (Frankfurter, dados do Banco Central Europeu). Chamada direto do navegador.
/// Falha aqui não é erro do app: só registra no console (Console.Error faria o Blazor mostrar a faixa de erro).
/// </summary>
public sealed class RatesService(HttpClient http)
{
    public async Task<RatesQuote?> FetchAsync()
    {
        try
        {
            var usd = await GetAsync("USD");
            var eur = await GetAsync("EUR");
            return new RatesQuote(usd.Rate, eur.Rate, usd.Date);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[renova] cotação indisponível: {ex.Message}");
            return null;
        }
    }

    private async Task<(decimal Rate, string Date)> GetAsync(string from)
    {
        await using var stream = await http.GetStreamAsync($"https://api.frankfurter.dev/v1/latest?base={from}&symbols=BRL");
        using var doc = await JsonDocument.ParseAsync(stream);
        var root = doc.RootElement;
        return (root.GetProperty("rates").GetProperty("BRL").GetDecimal(), root.GetProperty("date").GetString() ?? "");
    }
}
