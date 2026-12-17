using System.Net;
using System.Text;
using System.Text.Json;
using Crypto.Api;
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
}
