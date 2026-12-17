using Crypto.Api;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<CoinGeckoOptions>(builder.Configuration.GetSection("CoinGecko"));
builder.Services.AddHttpClient<CoinGeckoClient>(c =>
{
    c.BaseAddress = new Uri("https://api.coingecko.com/api/v3/");
    c.Timeout = TimeSpan.FromSeconds(15);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("CryptoPulse/1.0");
});
builder.Services.AddSingleton<PriceStore>();
builder.Services.AddSignalR();
builder.Services.AddOpenApi();
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
    p.WithOrigins("http://localhost:4200").AllowAnyHeader().AllowAnyMethod().AllowCredentials()));

if (builder.Configuration.GetValue("CoinGecko:Enabled", true))
    builder.Services.AddHostedService<PriceCollector>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseCors();
app.MapGet("/api/prices", (PriceStore store) => store.Latest);
app.MapHub<PricesHub>("/hubs/prices");

app.Run();

public partial class Program { }
