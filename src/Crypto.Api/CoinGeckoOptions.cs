namespace Crypto.Api;

public record CoinConfig(string Id, string Symbol, string Name, string BinanceSymbol);

public class CoinGeckoOptions
{
    public bool Enabled { get; set; } = true;
    public int IntervalSeconds { get; set; } = 60;
    public string? ApiKey { get; set; }
    public CoinConfig[] Coins { get; set; } =
    [
        new("bitcoin", "BTC", "Bitcoin", "BTCUSDT"),
        new("ethereum", "ETH", "Ethereum", "ETHUSDT"),
        new("solana", "SOL", "Solana", "SOLUSDT"),
        new("ripple", "XRP", "XRP", "XRPUSDT"),
        new("cardano", "ADA", "Cardano", "ADAUSDT"),
    ];
}
