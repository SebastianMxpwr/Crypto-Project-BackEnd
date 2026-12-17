using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Crypto.Api.Tests;

public class FxTests
{
    class FakeFrankfurter(bool fail = false) : HttpMessageHandler
    {
        public int Calls;
        public bool Fail = fail;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(Fail
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage { Content = new StringContent(
                    """{"amount":1.0,"base":"USD","date":"2026-12-17","rates":{"MXN":19.8562}}""", Encoding.UTF8, "application/json") });
        }
    }

    static WebApplicationFactory<Program> NewFactory(FakeFrankfurter fx) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("CoinGecko:Enabled", "false");
            // Only the network is faked: the real DI wiring (singleton, cache) is what gets tested.
            b.ConfigureTestServices(s => s.AddHttpClient(nameof(FxClient)).ConfigurePrimaryHttpMessageHandler(() => fx));
        });

    [Fact]
    public async Task Fx_returns_contract_json_and_caches()
    {
        var fake = new FakeFrankfurter();
        await using var f = NewFactory(fake);
        var http = f.CreateClient();

        var res = await http.GetAsync("/api/fx/usd-mxn");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var j = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("USD", j.GetProperty("base").GetString());
        Assert.Equal("MXN", j.GetProperty("quote").GetString());
        Assert.Equal(19.8562m, j.GetProperty("rate").GetDecimal());
        Assert.Equal("2026-12-17", j.GetProperty("date").GetString());

        await http.GetAsync("/api/fx/usd-mxn");
        Assert.Equal(1, fake.Calls);
    }

    [Fact]
    public async Task Fx_503_when_source_fails_without_cache()
    {
        await using var f = NewFactory(new FakeFrankfurter(fail: true));
        var res = await f.CreateClient().GetAsync("/api/fx/usd-mxn");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        Assert.Contains("Tipo de cambio no disponible", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Fx_serves_stale_cache_when_source_fails_after_expiry()
    {
        var fake = new FakeFrankfurter();
        var clock = new Clock();
        var fx = new FxClient(new HttpClient(fake) { BaseAddress = new Uri("https://x.test/v1/") }, clock);
        Assert.NotNull(await fx.GetUsdMxnAsync());
        clock.Now += TimeSpan.FromHours(2);
        fake.Fail = true;
        Assert.Equal(19.8562m, (await fx.GetUsdMxnAsync())!.Rate);
        Assert.Equal(2, fake.Calls);
    }

    class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
