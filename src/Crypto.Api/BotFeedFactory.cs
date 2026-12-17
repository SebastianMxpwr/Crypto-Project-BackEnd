using Crypto.MarketData;

namespace Crypto.Api;

public interface IBotFeedFactory
{
    ILiveFeed Create(BotStartRequest request, CoinConfig coin, TimeSpan span, int seed);
}

public sealed class BotFeedFactory(BinanceKlinesClient binance, IConfiguration config) : IBotFeedFactory
{
    public ILiveFeed Create(BotStartRequest r, CoinConfig coin, TimeSpan span, int seed) => r.Mode == "demo"
        ? new DemoLiveFeed(seed, span, TimeSpan.FromMilliseconds(config.GetValue("Bot:DemoCandleMs", 1000)))
        : new BinanceLiveFeed(binance, coin.BinanceSymbol, r.Interval, span, TimeSpan.FromSeconds(config.GetValue("Bot:OnlinePollSeconds", 10.0)));
}
