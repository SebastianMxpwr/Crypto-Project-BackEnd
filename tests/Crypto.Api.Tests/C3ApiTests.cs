using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Crypto.Api.Tests;

public class C3ApiTests
{
    static WebApplicationFactory<Program> NewFactory(decimal? btcPrice = 30000m) => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
    {
        b.UseSetting("CoinGecko:Enabled", "false");
        b.UseSetting("MarketData:DbPath", Path.Combine(Path.GetTempPath(), $"cp-{Guid.NewGuid():N}.db"));
        b.UseSetting("Portfolio:DbPath", Path.Combine(Path.GetTempPath(), $"cp-pf-{Guid.NewGuid():N}.db"));
        b.ConfigureTestServices(s =>
        {
            var store = new PriceStore();
            if (btcPrice is { } p) store.Set([new PriceSnapshot("bitcoin", "BTC", "Bitcoin", p, null, DateTime.UtcNow)]);
            s.AddSingleton(store);
        });
    });

    static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");
    static async Task<JsonElement> Json(HttpResponseMessage r) => JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.Clone();
    static string Iso(int daysAgo) => DateTimeOffset.UtcNow.AddDays(-daysAgo).ToString("o");

    [Fact]
    public async Task Post_without_price_uses_current_price()
    {
        await using var f = NewFactory();

        var r = await f.CreateClient().PostAsync("/api/portfolio/trades", Body("""{"coinId":"bitcoin","side":"buy","quantity":0.5}"""));

        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var t = await Json(r);
        Assert.Equal(30000m, t.GetProperty("priceUsd").GetDecimal());
        Assert.True(t.GetProperty("id").GetInt64() > 0);
    }

    [Fact]
    public async Task Unknown_coin_returns_400()
    {
        await using var f = NewFactory();

        var r = await f.CreateClient().PostAsync("/api/portfolio/trades", Body("""{"coinId":"dogecoin","side":"buy","quantity":1}"""));

        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace((await Json(r)).GetProperty("error").GetString()));
    }

    [Fact]
    public async Task Oversell_returns_409_with_message()
    {
        await using var f = NewFactory();
        var http = f.CreateClient();
        await http.PostAsync("/api/portfolio/trades", Body("""{"coinId":"bitcoin","side":"buy","quantity":0.2}"""));

        var r = await http.PostAsync("/api/portfolio/trades", Body("""{"coinId":"bitcoin","side":"sell","quantity":0.5}"""));

        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal("No tienes suficiente BTC para vender 0.5", (await Json(r)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task No_price_returns_503()
    {
        await using var f = NewFactory(btcPrice: null);

        var r = await f.CreateClient().PostAsync("/api/portfolio/trades", Body("""{"coinId":"bitcoin","side":"buy","quantity":1}"""));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace((await Json(r)).GetProperty("error").GetString()));
    }

    [Fact]
    public async Task Deleting_a_buy_that_leaves_negative_returns_409_and_keeps_it()
    {
        await using var f = NewFactory();
        var http = f.CreateClient();
        var buy = await Json(await http.PostAsync("/api/portfolio/trades", Body($$"""{"coinId":"bitcoin","side":"buy","quantity":1,"priceUsd":100,"executedAt":"{{Iso(2)}}"}""")));
        await http.PostAsync("/api/portfolio/trades", Body($$"""{"coinId":"bitcoin","side":"sell","quantity":1,"priceUsd":150,"executedAt":"{{Iso(1)}}"}"""));

        var r = await http.DeleteAsync($"/api/portfolio/trades/{buy.GetProperty("id").GetInt64()}");

        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal(2, (await Json(await http.GetAsync("/api/portfolio/trades"))).GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await http.DeleteAsync("/api/portfolio/trades/999")).StatusCode);
    }

    [Fact]
    public async Task Portfolio_computes_numbers_and_nulls_without_price()
    {
        await using var f = NewFactory();
        var http = f.CreateClient();
        // BTC: 2@100 + 2@200, sell 1@250 -> qty 3, avg 150, cost 450, realized 100. Price 30000.
        foreach (var b in new[] { $$"""{"coinId":"bitcoin","side":"buy","quantity":2,"priceUsd":100,"executedAt":"{{Iso(3)}}"}""",
                                  $$"""{"coinId":"bitcoin","side":"buy","quantity":2,"priceUsd":200,"executedAt":"{{Iso(2)}}"}""",
                                  $$"""{"coinId":"bitcoin","side":"sell","quantity":1,"priceUsd":250,"executedAt":"{{Iso(1)}}"}""",
                                  $$"""{"coinId":"solana","side":"buy","quantity":10,"priceUsd":20,"executedAt":"{{Iso(1)}}"}""" })
            Assert.Equal(HttpStatusCode.Created, (await http.PostAsync("/api/portfolio/trades", Body(b))).StatusCode);

        var j = await Json(await http.GetAsync("/api/portfolio"));

        var btc = j.GetProperty("positions")[0];
        Assert.Equal("BTC", btc.GetProperty("symbol").GetString());
        Assert.Equal((3m, 150m, 450m, 100m, 90000m, 89550m), (btc.GetProperty("quantity").GetDecimal(), btc.GetProperty("avgCostUsd").GetDecimal(),
            btc.GetProperty("costBasisUsd").GetDecimal(), btc.GetProperty("realizedPnlUsd").GetDecimal(),
            btc.GetProperty("valueUsd").GetDecimal(), btc.GetProperty("unrealizedPnlUsd").GetDecimal()));
        Assert.Equal(19900m, btc.GetProperty("unrealizedPct").GetDecimal());
        var sol = j.GetProperty("positions")[1];
        Assert.Equal("solana", sol.GetProperty("coinId").GetString());
        Assert.Equal(JsonValueKind.Null, sol.GetProperty("priceUsd").ValueKind);
        Assert.Equal(JsonValueKind.Null, sol.GetProperty("valueUsd").ValueKind);
        var tot = j.GetProperty("totals");
        Assert.Equal((650m, 100m), (tot.GetProperty("costBasisUsd").GetDecimal(), tot.GetProperty("realizedPnlUsd").GetDecimal()));
        Assert.Equal(JsonValueKind.Null, tot.GetProperty("valueUsd").ValueKind);
        Assert.Equal(JsonValueKind.Null, tot.GetProperty("totalPnlUsd").ValueKind);
    }
}
