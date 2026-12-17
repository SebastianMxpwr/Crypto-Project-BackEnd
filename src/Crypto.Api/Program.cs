using Crypto.Api;
using Crypto.MarketData;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<CoinGeckoOptions>(builder.Configuration.GetSection("CoinGecko"));
builder.Services.AddHttpClient<CoinGeckoClient>(c =>
{
    c.BaseAddress = new Uri("https://api.coingecko.com/api/v3/");
    c.Timeout = TimeSpan.FromSeconds(15);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("CryptoPulse/1.0");
});
builder.Services.AddHttpClient(nameof(FxClient), c =>
{
    c.BaseAddress = new Uri(builder.Configuration["Fx:BaseUrl"] ?? "https://api.frankfurter.dev/v1/");
    c.Timeout = TimeSpan.FromSeconds(15);
});
// Singleton so the 1 h cache survives between requests (a typed client would be transient).
builder.Services.AddSingleton(sp => new FxClient(sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(FxClient)), TimeProvider.System));
builder.Services.AddHttpClient<BinanceKlinesClient>(c =>
{
    c.BaseAddress = new Uri(BinanceKlinesClient.BaseUrl);
    c.Timeout = TimeSpan.FromSeconds(30);
});
builder.Services.AddSingleton(_ => new HistoricalStore(builder.Configuration["MarketData:DbPath"]));
builder.Services.AddSingleton<HistoryService>();
builder.Services.AddSingleton(_ => new PortfolioStore(builder.Configuration["Portfolio:DbPath"]));
builder.Services.AddSingleton<PriceStore>();
builder.Services.AddSingleton<IBotFeedFactory, BotFeedFactory>();
builder.Services.AddSingleton<BotRunner>();
builder.Services.AddSignalR();
builder.Services.AddOpenApi();
var origins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() is { Length: > 0 } o ? o : ["http://localhost:4200"];
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
    p.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod().AllowCredentials()));

if (builder.Configuration.GetValue("CoinGecko:Enabled", true))
    builder.Services.AddHostedService<PriceCollector>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseCors();
app.MapGet("/api/prices", (PriceStore store) => store.Latest);
app.MapGet("/api/coins/{id}/history", async (string id, string? range, HistoryService history, CancellationToken ct) =>
{
    if (!history.TryGetCoin(id, out var coin)) return Results.NotFound(new { error = "Moneda no encontrada" });
    if (!HistoryService.Ranges.TryGetValue(range ?? "7d", out var spec)) return Results.BadRequest(new { error = "Rango no válido" });
    var res = await history.GetAsync(coin, range ?? "7d", spec, ct);
    return res is null ? Results.Json(new { error = "Historial no disponible" }, statusCode: 503) : Results.Ok(res);
});
app.MapBotEndpoints();
app.MapPortfolioEndpoints();
app.MapFxEndpoints();
app.MapHub<PricesHub>("/hubs/prices");
app.MapHub<BotHub>("/hubs/bot");

app.Run();

public partial class Program { }
