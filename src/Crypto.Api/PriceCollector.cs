using System.Net;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace Crypto.Api;

public class PriceCollector(
    CoinGeckoClient client,
    PriceStore store,
    IHubContext<PricesHub> hub,
    IOptions<CoinGeckoOptions> options,
    ILogger<PriceCollector> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var interval = TimeSpan.FromSeconds(options.Value.IntervalSeconds);
        using var timer = new PeriodicTimer(interval);
        do
        {
            var rateLimited = await RefreshAsync(ct);
            timer.Period = rateLimited ? interval * 2 : interval;
        } while (await timer.WaitForNextTickAsync(ct));
    }

    /// <summary>Un ciclo de actualizacion. Devuelve true si CoinGecko respondio 429.</summary>
    public async Task<bool> RefreshAsync(CancellationToken ct)
    {
        try
        {
            var snapshot = await client.GetPricesAsync(ct);
            store.Set(snapshot);
            await hub.Clients.All.SendAsync("prices", snapshot, ct);
            log.LogInformation("Precios actualizados: {Count} monedas", snapshot.Length);
        }
        catch (HttpRequestException ex)
        {
            log.LogWarning("No se pudo consultar CoinGecko ({Status}): {Message}. Se conserva el ultimo snapshot",
                ex.StatusCode, ex.Message);
            return ex.StatusCode == HttpStatusCode.TooManyRequests;
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning("Respuesta invalida o tiempo agotado de CoinGecko: {Message}. Se conserva el ultimo snapshot", ex.Message);
        }
        return false;
    }
}
