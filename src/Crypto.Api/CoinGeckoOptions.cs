namespace Crypto.Api;

public record CoinConfig(string Id, string Symbol, string Name);

public class CoinGeckoOptions
{
    public bool Enabled { get; set; } = true;
    public int IntervalSeconds { get; set; } = 60;
    public string? ApiKey { get; set; }
    public CoinConfig[] Coins { get; set; } =
    [
        new("bitcoin", "BTC", "Bitcoin"),
        new("ethereum", "ETH", "Ethereum"),
        new("solana", "SOL", "Solana"),
        new("ripple", "XRP", "XRP"),
        new("cardano", "ADA", "Cardano"),
    ];
}
