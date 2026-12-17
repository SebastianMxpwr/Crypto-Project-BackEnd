using Microsoft.AspNetCore.Mvc.Testing;

namespace Crypto.Api.Tests;

public class CorsTests
{
    static async Task<string?> AllowOrigin(string origin)
    {
        await using var f = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("CoinGecko:Enabled", "false");
            b.UseSetting("MarketData:DbPath", Path.Combine(Path.GetTempPath(), $"cp-{Guid.NewGuid():N}.db"));
            b.UseSetting("Portfolio:DbPath", Path.Combine(Path.GetTempPath(), $"cp-pf-{Guid.NewGuid():N}.db"));
            b.UseSetting("Cors:Origins:0", "http://front.test");
        });
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/prices");
        req.Headers.Add("Origin", origin);
        var r = await f.CreateClient().SendAsync(req);
        return r.Headers.TryGetValues("Access-Control-Allow-Origin", out var v) ? v.Single() : null;
    }

    [Fact]
    public async Task Configured_origin_is_allowed() => Assert.Equal("http://front.test", await AllowOrigin("http://front.test"));

    [Fact]
    public async Task Unconfigured_origin_is_not_allowed() => Assert.Null(await AllowOrigin("http://evil.test"));
}
