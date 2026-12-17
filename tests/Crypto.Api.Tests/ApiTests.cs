using System.Net;
using System.Text;
using System.Text.Json;
using Crypto.Api;
using Crypto.MarketData;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Crypto.Api.Tests;

public class ApiTests
{
    const string Sample = """
    {"bitcoin":{"usd":67000.5,"usd_24h_change":1.5,"last_updated_at":1700000000},
     "ethereum":{"usd":3500,"usd_24h_change":-2.25,"last_updated_at":1700000001},
     "solana":{"usd":150.1,"usd_24h_change":0.1,"last_updated_at":1700000002},
     "ripple":{"usd":0.6,"usd_24h_change":3,"last_updated_at":1700000003},
     "cardano":{"usd":0.45,"usd_24h_change":-1,"last_updated_at":1700000004}}
    """;

    class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> f) : HttpMessageHandler
    {
        public HttpRequestMessage? Last;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        { Last = r; return Task.FromResult(f(r)); }
    }

    static HttpResponseMessage Json(string body, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    static CoinGeckoClient NewClient(FakeHandler h, string? key = null) =>
        new(new HttpClient(h) { BaseAddress = new Uri("https://x.test/api/v3/") },
            Options.Create(new CoinGeckoOptions { ApiKey = key }));

    [Fact]
    public async Task Client_maps_sample_to_five_snapshots()
    {
        var r = await NewClient(new FakeHandler(_ => Json(Sample))).GetPricesAsync();
        Assert.Equal(5, r.Length);
        Assert.Equal(("ripple", "XRP", "XRP"), (r[3].Id, r[3].Symbol, r[3].Name));
        Assert.Equal(("bitcoin", "BTC", "Bitcoin", 67000.5m), (r[0].Id, r[0].Symbol, r[0].Name, r[0].PriceUsd));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000).UtcDateTime, r[0].UpdatedAt);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("k123", true)]
    public async Task Client_sends_key_header_only_with_apikey(string? key, bool expected)
    {
        var h = new FakeHandler(_ => Json(Sample));
        await NewClient(h, key).GetPricesAsync();
        Assert.Equal(expected, h.Last!.Headers.Contains("x-cg-demo-api-key"));
    }

    [Theory]
    [InlineData(500, "{}")]
    [InlineData(200, "no es json")]
    public async Task Collector_keeps_previous_snapshot_on_failure(int code, string body)
    {
        var store = new PriceStore();
        var prev = new[] { new PriceSnapshot("bitcoin", "BTC", "Bitcoin", 1m, 0, DateTime.UtcNow) };
        store.Set(prev);
        var hub = new ServiceCollection().AddLogging().AddSignalR().Services.BuildServiceProvider()
            .GetRequiredService<IHubContext<PricesHub>>();
        var c = new PriceCollector(NewClient(new FakeHandler(_ => Json(body, (HttpStatusCode)code))), store, hub,
            Options.Create(new CoinGeckoOptions()), NullLogger<PriceCollector>.Instance);

        await c.RefreshAsync(default);

        Assert.Same(prev, store.Latest);
    }

    static WebApplicationFactory<Program> NewFactory() =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("CoinGecko:Enabled", "false"));

    [Fact]
    public async Task Get_prices_returns_contract_json()
    {
        await using var f = NewFactory();
        f.Services.GetRequiredService<PriceStore>().Set(
            [new PriceSnapshot("bitcoin", "BTC", "Bitcoin", 67000.5m, 1.5, new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc))]);

        var res = await f.CreateClient().GetAsync("/api/prices");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var el = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement[0];
        Assert.Equal(["id", "symbol", "name", "priceUsd", "change24hPct", "updatedAt"],
            el.EnumerateObject().Select(p => p.Name));
        Assert.Equal("2024-01-02T03:04:05Z", el.GetProperty("updatedAt").GetString());
    }

    [Fact]
    public async Task Cors_preflight_from_localhost_4200_allowed()
    {
        await using var f = NewFactory();
        var req = new HttpRequestMessage(HttpMethod.Options, "/hubs/prices/negotiate");
        req.Headers.Add("Origin", "http://localhost:4200");
        req.Headers.Add("Access-Control-Request-Method", "POST");

        var res = await f.CreateClient().SendAsync(req);

        Assert.Equal("http://localhost:4200", res.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal("true", res.Headers.GetValues("Access-Control-Allow-Credentials").Single());
    }

    // ---- C2: historial de velas ----

    /// <summary>Binance falso: genera velas cerradas desde startTime (alineado) hasta ahora.</summary>
    class FakeBinance(bool fail = false) : HttpMessageHandler
    {
        public int Calls;
        public bool Fail = fail;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            await Task.Delay(100, ct); // deja que peticiones simultaneas se encimen
            if (Fail) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            var q = System.Web.HttpUtility.ParseQueryString(r.RequestUri!.Query);
            long step = q["interval"] switch { "1h" => 3600, "4h" => 14400, _ => 86400 } * 1000L;
            long start = (long.Parse(q["startTime"]!) + step - 1) / step * step;
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var rows = new List<string>();
            for (long t = start; t + step - 1 < now && rows.Count < 1000; t += step)
                rows.Add($"[{t},\"1\",\"2\",\"0.5\",\"1.5\",\"10\",{t + step - 1},\"0\",1,\"0\",\"0\",\"0\"]");
            return Json($"[{string.Join(',', rows)}]");
        }
    }

    static WebApplicationFactory<Program> NewHistoryFactory(FakeBinance binance, string db) =>
        NewFactory().WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddSingleton(new HistoricalStore(db));
            s.AddSingleton(new BinanceKlinesClient(new HttpClient(binance), pause: TimeSpan.Zero));
        }));

    static string TempDb() => Path.Combine(Path.GetTempPath(), $"cp-{Guid.NewGuid():N}.db");

    [Fact]
    public async Task History_7d_returns_168_hourly_candles_with_contract()
    {
        await using var f = NewHistoryFactory(new FakeBinance(), TempDb());

        var res = await f.CreateClient().GetAsync("/api/coins/bitcoin/history");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var root = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(["id", "symbol", "range", "interval", "candles"], root.EnumerateObject().Select(p => p.Name));
        Assert.Equal(("bitcoin", "BTC", "7d", "1h"), (root.GetProperty("id").GetString(), root.GetProperty("symbol").GetString(),
            root.GetProperty("range").GetString(), root.GetProperty("interval").GetString()));
        var c = root.GetProperty("candles");
        Assert.Equal(168, c.GetArrayLength());
        Assert.Equal(["time", "open", "high", "low", "close", "volume"], c[0].EnumerateObject().Select(p => p.Name));
        var times = c.EnumerateArray().Select(e => e.GetProperty("time").GetInt64()).ToArray();
        Assert.Equal(times.Order(), times);
        Assert.All(times.Zip(times.Skip(1)), p => Assert.Equal(3600, p.Second - p.First));
        Assert.True(times[0] < 10_000_000_000); // segundos, no ms
    }

    [Fact]
    public async Task History_unknown_coin_404_and_bad_range_400()
    {
        await using var f = NewHistoryFactory(new FakeBinance(), TempDb());
        var http = f.CreateClient();

        var r1 = await http.GetAsync("/api/coins/dogecoin/history");
        var r2 = await http.GetAsync("/api/coins/bitcoin/history?range=5y");

        Assert.Equal(HttpStatusCode.NotFound, r1.StatusCode);
        Assert.Equal("Moneda no encontrada", JsonDocument.Parse(await r1.Content.ReadAsStringAsync()).RootElement.GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, r2.StatusCode);
        Assert.Equal("Rango no válido", JsonDocument.Parse(await r2.Content.ReadAsStringAsync()).RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task History_second_request_within_sync_window_does_not_call_binance()
    {
        var b = new FakeBinance();
        await using var f = NewHistoryFactory(b, TempDb());
        var http = f.CreateClient();

        await http.GetAsync("/api/coins/ethereum/history?range=30d");
        var calls = b.Calls;
        var res = await http.GetAsync("/api/coins/ethereum/history?range=30d");

        Assert.True(calls > 0);
        Assert.Equal(calls, b.Calls);
        Assert.Equal(180, JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.GetProperty("candles").GetArrayLength());
    }

    [Fact]
    public async Task History_binance_down_serves_stored_or_503()
    {
        var db = TempDb();
        var b = new FakeBinance();
        await using var f = NewHistoryFactory(b, db);
        // sin datos y Binance caido -> 503
        b.Fail = true;
        var empty = await f.CreateClient().GetAsync("/api/coins/solana/history?range=1y");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, empty.StatusCode);
        Assert.Equal("Historial no disponible", JsonDocument.Parse(await empty.Content.ReadAsStringAsync()).RootElement.GetProperty("error").GetString());

        // con datos guardados y Binance caido -> 200 con lo guardado
        b.Fail = false;
        new HistoricalStore(db).Save("ADAUSDT", "1h", Enumerable.Range(1, 5).Select(i =>
            new Crypto.Core.Candle(DateTimeOffset.UtcNow.AddHours(-i), 1, 2, 0.5, 1.5, 10)));
        b.Fail = true;
        var stored = await f.CreateClient().GetAsync("/api/coins/cardano/history");
        Assert.Equal(HttpStatusCode.OK, stored.StatusCode);
        Assert.Equal(5, JsonDocument.Parse(await stored.Content.ReadAsStringAsync()).RootElement.GetProperty("candles").GetArrayLength());
    }

    [Fact]
    public async Task History_simultaneous_requests_download_once()
    {
        var b = new FakeBinance();
        await using var f = NewHistoryFactory(b, TempDb());
        var http = f.CreateClient();

        var rs = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => http.GetAsync("/api/coins/bitcoin/history")));

        Assert.All(rs, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(1, b.Calls); // 168 velas caben en una pagina
    }
}
