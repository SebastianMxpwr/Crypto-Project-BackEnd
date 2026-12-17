using System.Globalization;
using Crypto.Backtest;
using Crypto.Core;
using Crypto.MarketData;

namespace Crypto.Api;

public record BacktestRequest(string Source, string CoinId, string Interval, string? From, string? To, int? Seed, int? Candles,
    string? Strategy, Dictionary<string, double>? Params, bool RegimeFilter, double InitialCash);
public record WalkForwardRequest(string CoinId, string Interval, string? From, int? Train, int? Test, string? Strategy, bool RegimeFilter, double InitialCash);
public record CompareRequest(string CoinId, string Interval, string? From, string? Until, int? Train, int? Test, bool IncludeHoldout, double InitialCash);
public record BacktestResponse(Metrics Metrics, EquityPoint[] Equity, TradeDto[] Trades, int CandlesCount);
public record WalkForwardResponse(IReadOnlyList<WindowResult> Windows, Metrics OutOfSample, EquityPoint[] Equity);

public static class BotEndpoints
{
    private static readonly string[] BacktestIntervals = ["1h", "4h", "1d"];
    private static readonly DateTimeOffset DefaultFrom = new(2022, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private const int MinTrain = 150; // largest slow of the walk-forward grid
    private const int MinCandles = 100;

    public static void MapBotEndpoints(this WebApplication app)
    {
        app.MapGet("/api/bot", (BotRunner bot) => bot.Status());
        app.MapGet("/api/bot/snapshot", (BotRunner bot) => bot.Snapshot());
        app.MapPost("/api/bot/start", async (BotStartRequest q, BotRunner bot) =>
        {
            try { return Results.Ok(await bot.StartAsync(q)); }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
            catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
        });
        app.MapGet("/api/strategies", () => StrategyCatalog.All);
        app.MapPost("/api/bot/stop", async (BotRunner bot) => Results.Ok(await bot.StopAsync()));

        app.MapPost("/api/backtest/run", (BacktestRequest q, HistoryService coins, HistoricalStore store, BinanceKlinesClient client, ILogger<BacktestRequest> log, CancellationToken ct) =>
            Guard(async () =>
            {
                var interval = Check(q.Interval, q.InitialCash);
                var strategy = StrategyCatalog.Create(q.Strategy ?? "sma-cross", q.Params, q.RegimeFilter);
                List<Candle> candles;
                if (q.Source == "synthetic")
                {
                    int n = q.Candles ?? 5000;
                    if (n is < 100 or > 20000) throw new ArgumentException("Las velas deben estar entre 100 y 20,000");
                    candles = [.. new SyntheticFeed(q.Seed ?? 42, interval: TimeSpan.FromHours(Hours(interval))).Generate(n)];
                }
                else if (q.Source == "binance")
                    candles = await LoadReal(q.CoinId, interval, ParseDate(q.From, "from") ?? DefaultFrom, ParseDate(q.To, "to"), coins, store, client, log, ct);
                else throw new ArgumentException("La fuente debe ser synthetic o binance");
                if (candles.Count < MinCandles) throw new ArgumentException("No hay suficientes velas para el backtest");

                var r = BacktestEngine.Run(candles, strategy, new RiskSettings(), new SimulatedBroker(), q.InitialCash,
                    candlesPerYear: Intervals.CandlesPerYear(interval));
                return new BacktestResponse(r.Metrics, Curve(r.Equity, candles, 0), [.. r.Trades.Select(TradeDto.From)], candles.Count);
            }));

        app.MapPost("/api/backtest/walkforward", (WalkForwardRequest q, HistoryService coins, HistoricalStore store, BinanceKlinesClient client, ILogger<BacktestRequest> log, CancellationToken ct) =>
            Guard(async () =>
            {
                var interval = Check(q.Interval, q.InitialCash);
                var id = q.Strategy ?? "sma-cross";
                StrategyCatalog.Info(id);
                int train = q.Train ?? 4320, test = q.Test ?? 720;
                if (train < MinTrain || test < 1) throw new ArgumentException($"train debe ser al menos {MinTrain} y test mayor que 0");
                var candles = await LoadReal(q.CoinId, interval, ParseDate(q.From, "from") ?? DefaultFrom, null, coins, store, client, log, ct);
                if (candles.Count < train + test) throw new ArgumentException("No hay suficientes velas para una ventana");

                var r = WalkForward.Run(candles, train, test, new RiskSettings(), new SimulatedBroker(), StrategyCatalog.Grid(id),
                    p => StrategyCatalog.Create(id, p, q.RegimeFilter), q.InitialCash, Intervals.CandlesPerYear(interval));
                return new WalkForwardResponse(r.Windows, r.OutOfSample, Curve(r.Equity, candles, train)); // equity starts at the first test candle
            }));

        app.MapPost("/api/backtest/compare", (CompareRequest q, HistoryService coins, HistoricalStore store, BinanceKlinesClient client, ILogger<BacktestRequest> log, CancellationToken ct) =>
            Guard(async () =>
            {
                var interval = Check(q.Interval, q.InitialCash);
                var (dTrain, dTest) = Compare.DefaultWindows(interval);
                int train = q.Train ?? dTrain, test = q.Test ?? dTest;
                if (train < MinTrain || test < 1) throw new ArgumentException($"train debe ser al menos {MinTrain} y test mayor que 0");
                // The last year is held out (not used to compare) unless asked otherwise.
                DateTimeOffset? until = q.IncludeHoldout ? null : ParseDate(q.Until, "until") ?? DateTimeOffset.UtcNow.AddDays(-365);
                var candles = await LoadReal(q.CoinId, interval, ParseDate(q.From, "from") ?? DefaultFrom, null, coins, store, client, log, ct);
                return Compare.Run(candles, until, train, test, new RiskSettings(), new SimulatedBroker(), q.InitialCash, Intervals.CandlesPerYear(interval))
                    ?? throw new ArgumentException("No hay suficientes velas para una ventana");
            }));
    }

    private static async Task<IResult> Guard<T>(Func<Task<T>> work)
    {
        try { return Results.Ok(await work()); }
        catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
    }

    private static string Check(string interval, double cash)
    {
        if (!BacktestIntervals.Contains(interval)) throw new ArgumentException("Intervalo no permitido (1h, 4h, 1d)");
        if (cash is < 100 or > 10_000_000) throw new ArgumentException("El capital inicial debe estar entre 100 y 10,000,000");
        return interval;
    }

    private static int Hours(string interval) => interval switch { "1h" => 1, "4h" => 4, _ => 24 };

    private static DateTimeOffset? ParseDate(string? s, string name) => s is null ? null
        : DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d
        : throw new ArgumentException($"{name}: fecha no válida (usa AAAA-MM-DD)");

    private static async Task<List<Candle>> LoadReal(string coinId, string interval, DateTimeOffset from, DateTimeOffset? to,
        HistoryService coins, HistoricalStore store, BinanceKlinesClient client, ILogger log, CancellationToken ct)
    {
        if (!coins.TryGetCoin(coinId, out var coin)) throw new ArgumentException("Moneda no encontrada");
        try { await store.SyncAsync(client, coin.BinanceSymbol, interval, from, ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning("No se pudo sincronizar con Binance: {Message}. Se usa lo guardado", ex.Message);
        }
        return store.Load(coin.BinanceSymbol, interval, from, to);
    }

    /// <summary>At most 1000 points: every k-th one plus always the last. equity[j] belongs to candles[offset + j].</summary>
    private static EquityPoint[] Curve(IReadOnlyList<double> equity, IReadOnlyList<Candle> candles, int offset)
    {
        int k = Math.Max(1, (int)Math.Ceiling(equity.Count / 999.0));
        var idx = Enumerable.Range(0, equity.Count).Where(i => i % k == 0).ToList();
        if (equity.Count > 0 && idx[^1] != equity.Count - 1) idx.Add(equity.Count - 1);
        return [.. idx.Select(i => new EquityPoint(candles[offset + i].Time.ToUnixTimeSeconds(), equity[i]))];
    }
}
