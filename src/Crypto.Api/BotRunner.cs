using Crypto.Backtest;
using Crypto.Core;
using Crypto.MarketData;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace Crypto.Api;

public record BotStartRequest(string Mode, string CoinId, string Interval, string? Strategy,
    Dictionary<string, double>? Params, bool RegimeFilter, double InitialCash, int? Seed);
public record EquityPoint(long Time, double Equity);
public record TradeDto(DateTimeOffset EntryTime, DateTimeOffset ExitTime, double EntryPrice, double ExitPrice, double Qty,
    double NetPnl, double Fees, string Reason)
{
    public static TradeDto From(Trade t) => new(t.EntryTime, t.ExitTime, t.EntryPrice, t.ExitPrice, t.Qty, t.NetPnl, t.Fees,
        t.ExitReason == "stop-loss" ? "stop" : t.ExitReason); // contract name for the broker's "stop-loss"
}
public record PositionDto(double Qty, double EntryPrice, double StopPrice, DateTimeOffset EntryTime);
public record BotStatusDto(string State, string? Mode, string? CoinId, string? Symbol, string? Interval, string? Strategy, string? StrategyName,
    Dictionary<string, double>? Params, bool RegimeFilter, int? Seed, DateTimeOffset? StartedAt, double InitialCash, double Equity, double Cash, PositionDto? Position,
    double DayStartEquity, double MaxDailyLossPct, DateTimeOffset? KillSwitchAt, Metrics Metrics, int CandlesProcessed,
    DateTimeOffset? LastCandleTime, string? Error);
public record BotSnapshot(BotStatusDto Status, CandleDto[] Candles, EquityPoint[] Equity, TradeDto[] Trades);

/// <summary>The single simulated bot of the API. Simulation only: no keys, no real orders.</summary>
public sealed class BotRunner(IBotFeedFactory feeds, HistoryService history, IHubContext<BotHub> hub, ILogger<BotRunner> log) : IAsyncDisposable
{
    public static readonly IReadOnlyDictionary<string, TimeSpan> Intervals = new Dictionary<string, TimeSpan>
    {
        ["1m"] = TimeSpan.FromMinutes(1), ["5m"] = TimeSpan.FromMinutes(5), ["15m"] = TimeSpan.FromMinutes(15), ["1h"] = TimeSpan.FromHours(1),
    };
    private const int BufferSize = 500;

    private sealed class Run(BotStartRequest req, CoinConfig coin, int? seed, BotSession session)
    {
        public BotStartRequest Req = req; public CoinConfig Coin = coin; public int? Seed = seed; public BotSession Session = session;
        public string State = "running"; public string? Error;
        public DateTimeOffset StartedAt = DateTimeOffset.UtcNow;
        public CancellationTokenSource Cts = new();
        public Task Task = Task.CompletedTask;
        public List<CandleDto> Candles = []; public List<EquityPoint> Equity = [];
        public DateTimeOffset? LastCandleTime;
        public string StrategyId = ""; public Dictionary<string, double> Resolved = [];
    }

    private readonly object _gate = new(); // HTTP requests read the state while the loop writes it
    private Run? _run;

    public BotStatusDto Status() { lock (_gate) return Build(_run); }

    public BotSnapshot Snapshot()
    {
        lock (_gate)
            return new(Build(_run), _run?.Candles.ToArray() ?? [], _run?.Equity.ToArray() ?? [],
                _run?.Session.Trades.Select(TradeDto.From).ToArray() ?? []);
    }

    /// <summary>ArgumentException = invalid request (400); InvalidOperationException = already running (409).</summary>
    public async Task<BotStatusDto> StartAsync(BotStartRequest q)
    {
        if (q.Mode is not ("demo" or "online")) throw new ArgumentException("Modo no válido (demo u online)");
        if (!history.TryGetCoin(q.CoinId, out var coin)) throw new ArgumentException("Moneda no encontrada");
        if (!Intervals.TryGetValue(q.Interval ?? "", out var span)) throw new ArgumentException("Intervalo no permitido (1m, 5m, 15m, 1h)");
        var id = q.Strategy ?? "sma-cross";
        var strategy = StrategyCatalog.Create(id, q.Params, q.RegimeFilter); // validates id, ranges and rules (ArgumentException)
        var resolved = StrategyCatalog.Resolve(id, q.Params);
        if (q.InitialCash is < 100 or > 10_000_000) throw new ArgumentException("El capital inicial debe estar entre 100 y 10,000,000");

        int? seed = q.Mode == "demo" ? q.Seed ?? Random.Shared.Next(1, 1_000_000) : null;
        Run run;
        lock (_gate)
        {
            if (_run?.State == "running") throw new InvalidOperationException("El bot ya está corriendo");
            var session = new BotSession(strategy, new RiskSettings(), new SimulatedBroker(), q.InitialCash,
                Crypto.Backtest.Intervals.CandlesPerYear(q.Interval));
            run = _run = new Run(q, coin, seed, session) { StrategyId = id, Resolved = resolved };
            var feed = feeds.Create(q, coin, span, seed ?? 0);
            feed.OnError = msg =>
            {
                lock (_gate) { if (run.State != "running" || run.Error == msg) return; run.Error = msg; }
                _ = BroadcastStatus(run);
            };
            run.Task = Task.Run(() => Loop(run, feed, run.Cts.Token));
        }
        await BroadcastStatus(run);
        return Status();
    }

    public async Task<BotStatusDto> StopAsync()
    {
        Run? run;
        lock (_gate)
        {
            run = _run;
            if (run is null || run.State != "running") return Build(run);
            run.Cts.Cancel();
        }
        await run.Task; // the loop never throws
        TradeDto? closed = null;
        lock (_gate)
        {
            if (run.State == "running")
            {
                int before = run.Session.Trades.Count;
                run.Session.Close("detenido");
                run.State = "stopped";
                if (run.Session.Trades.Count > before) closed = TradeDto.From(run.Session.Trades[^1]);
                if (run.Equity.Count > 0) run.Equity[^1] = run.Equity[^1] with { Equity = run.Session.Equity };
            }
        }
        if (closed is not null) await Send("trade", closed);
        await BroadcastStatus(run);
        return Status();
    }

    private async Task Loop(Run run, ILiveFeed feed, CancellationToken ct)
    {
        try
        {
            int n = 0;
            await foreach (var c in feed.StreamAsync(ct))
            {
                var dto = new CandleDto(c.Time.ToUnixTimeSeconds(), c.Open, c.High, c.Low, c.Close, c.Volume);
                bool warm = n++ < feed.WarmupCount;
                TradeDto[] fresh = [];
                BotStatusDto status = default!;
                double eq;
                lock (_gate)
                {
                    var s = run.Session;
                    Push(run.Candles, dto);
                    if (warm) s.Warm(c);
                    else
                    {
                        int before = s.Trades.Count;
                        s.OnCandle(c);
                        Push(run.Equity, new EquityPoint(dto.Time, s.Equity));
                        run.LastCandleTime = c.Time;
                        fresh = s.Trades.Skip(before).Select(TradeDto.From).ToArray();
                        if (s.KillSwitchTriggered) run.State = "killed";
                    }
                    eq = run.Session.Equity;
                    status = Build(run);
                }
                if (warm) continue;
                await Send("tick", new { candle = dto, equity = eq });
                foreach (var t in fresh) await Send("trade", t);
                await Send("status", status);
                if (status.State == "killed") break; // kill switch: the feed stops
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            log.LogWarning("El bot se detuvo por un error: {Message}", ex.Message);
            lock (_gate) run.Error = ex.Message;
            await BroadcastStatus(run);
        }
    }

    private static void Push<T>(List<T> buf, T item)
    {
        buf.Add(item);
        if (buf.Count > BufferSize) buf.RemoveAt(0);
    }

    private Task BroadcastStatus(Run run) { BotStatusDto s; lock (_gate) s = Build(run); return Send("status", s); }

    private async Task Send(string method, object arg)
    {
        try { await hub.Clients.All.SendAsync(method, arg); }
        catch (Exception ex) { log.LogWarning("No se pudo emitir {Method}: {Message}", method, ex.Message); }
    }

    private static BotStatusDto Build(Run? r)
    {
        if (r is null)
            return new("stopped", null, null, null, null, null, null, null, false, null, null, 0, 0, 0, null, 0, new RiskSettings().MaxDailyLossPct,
                null, new Metrics(0, 0, 0, 0, 0, null, 0, 0, false), 0, null, null);
        var s = r.Session;
        var p = s.Portfolio;
        return new(r.State, r.Req.Mode, r.Coin.Id, r.Coin.BinanceSymbol, r.Req.Interval, r.StrategyId, StrategyCatalog.Info(r.StrategyId).Name, r.Resolved, r.Req.RegimeFilter, r.Seed, r.StartedAt,
            s.InitialCash, s.Equity, s.Cash, p.InPosition ? new PositionDto(p.Qty, p.EntryPrice, p.StopPrice, p.EntryTime) : null,
            s.CandlesProcessed == 0 ? s.InitialCash : s.DayStartEquity, s.MaxDailyLossPct, s.KillSwitchTime, s.Metrics(), s.CandlesProcessed, r.LastCandleTime, r.Error);
    }

    public async ValueTask DisposeAsync()
    {
        try { await StopAsync(); } catch (Exception ex) { log.LogWarning("Error al detener el bot: {Message}", ex.Message); }
    }
}
