using System.Net;
using System.Text;
using System.Text.Json;
using Crypto.MarketData;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Crypto.Api.Tests;

public class B4ApiTests
{
    class Down : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }

    static WebApplicationFactory<Program> NewFactory() => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
    {
        b.UseSetting("CoinGecko:Enabled", "false");
        b.UseSetting("MarketData:DbPath", Path.Combine(Path.GetTempPath(), $"cp-{Guid.NewGuid():N}.db"));
        b.ConfigureTestServices(s => s.AddSingleton(new BinanceKlinesClient(new HttpClient(new Down()), pause: TimeSpan.Zero)));
    });

    static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");
    static async Task<JsonElement> Json(HttpResponseMessage r) => JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.Clone();

    [Fact]
    public async Task Strategies_follow_the_contract()
    {
        await using var f = NewFactory();

        var j = await Json(await f.CreateClient().GetAsync("/api/strategies"));

        Assert.Equal(["sma-cross", "mean-reversion", "breakout"], j.EnumerateArray().Select(s => s.GetProperty("id").GetString()));
        Assert.Equal(["id", "name", "description", "params"], j[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal(["key", "label", "min", "max", "step", "default"], j[0].GetProperty("params")[0].EnumerateObject().Select(p => p.Name));
        var z = j[1].GetProperty("params")[2];
        Assert.Equal(("exitZ", "Salida (z)", -1, 2, 0.1, 0), (z.GetProperty("key").GetString(), z.GetProperty("label").GetString(),
            z.GetProperty("min").GetDouble(), z.GetProperty("max").GetDouble(), z.GetProperty("step").GetDouble(), z.GetProperty("default").GetDouble()));
        Assert.Equal("Reversión a la media (Bollinger)", j[1].GetProperty("name").GetString());
    }

    [Theory]
    [InlineData("""{"mode":"demo","coinId":"bitcoin","interval":"1m","strategy":"breakout","params":{"entryN":10,"exitN":10},"regimeFilter":false,"initialCash":10000}""")]
    [InlineData("""{"mode":"demo","coinId":"bitcoin","interval":"1m","strategy":"mean-reversion","params":{"entryZ":99},"regimeFilter":true,"initialCash":10000}""")]
    [InlineData("""{"mode":"demo","coinId":"bitcoin","interval":"1m","strategy":"nope","params":{},"regimeFilter":false,"initialCash":10000}""")]
    public async Task Start_with_invalid_params_returns_400(string body)
    {
        await using var f = NewFactory();

        var r = await f.CreateClient().PostAsync("/api/bot/start", Body(body));

        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace((await Json(r)).GetProperty("error").GetString()));
    }

    [Fact]
    public async Task Start_reports_strategy_in_status()
    {
        await using var f = NewFactory();
        var http = f.CreateClient();

        var r = await http.PostAsync("/api/bot/start", Body("""{"mode":"demo","coinId":"bitcoin","interval":"1m","strategy":"breakout","params":{"entryN":30},"regimeFilter":true,"initialCash":10000}"""));
        await http.PostAsync("/api/bot/stop", null);

        var st = await Json(r);
        Assert.Equal(("breakout", "Ruptura (Donchian)", true), (st.GetProperty("strategy").GetString(), st.GetProperty("strategyName").GetString(), st.GetProperty("regimeFilter").GetBoolean()));
        Assert.Equal((30, 10), (st.GetProperty("params").GetProperty("entryN").GetInt32(), st.GetProperty("params").GetProperty("exitN").GetInt32()));
    }

    [Fact]
    public async Task Compare_with_too_few_candles_returns_400()
    {
        await using var f = NewFactory();

        var r = await f.CreateClient().PostAsync("/api/backtest/compare", Body("""{"coinId":"bitcoin","interval":"1h","initialCash":10000}"""));

        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace((await Json(r)).GetProperty("error").GetString()));
    }
}
