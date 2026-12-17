using System.Runtime.CompilerServices;
using Crypto.Core;

namespace Crypto.MarketData;

/// <summary>Geometric random walk with two Markov regimes (calm / volatile). Same seed => same candles.</summary>
public sealed class SyntheticFeed(int seed, double startPrice = 30000, TimeSpan? interval = null, DateTimeOffset? start = null) : IMarketFeed
{
    private const int SubSteps = 12;
    private readonly TimeSpan _interval = interval ?? TimeSpan.FromHours(1);
    private readonly DateTimeOffset _start = start ?? new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Delay between candles in StreamAsync (none by default).</summary>
    public TimeSpan StreamDelay { get; init; } = TimeSpan.Zero;

    public IReadOnlyList<Candle> Generate(int count) => Walk().Take(count).ToList();

    public async IAsyncEnumerable<Candle> StreamAsync([EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var c in Walk())
        {
            ct.ThrowIfCancellationRequested();
            yield return c;
            if (StreamDelay > TimeSpan.Zero) await Task.Delay(StreamDelay, ct);
        }
    }

    private IEnumerable<Candle> Walk()
    {
        var rng = new Random(seed);
        double price = startPrice;
        bool volatileRegime = false;
        double dt = _interval.TotalHours / 8760.0 / SubSteps; // years per sub-step
        for (var t = _start; ; t += _interval)
        {
            if (rng.NextDouble() < 0.01) volatileRegime = !volatileRegime;
            (double mu, double sigma) = volatileRegime ? (-0.10, 1.2) : (0.05, 0.45);
            double open = price, high = price, low = price;
            for (int i = 0; i < SubSteps; i++)
            {
                double z = Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(2 * Math.PI * rng.NextDouble());
                price *= Math.Exp((mu - sigma * sigma / 2) * dt + sigma * Math.Sqrt(dt) * z);
                high = Math.Max(high, price); low = Math.Min(low, price);
            }
            yield return new Candle(t, open, high, low, price, 100 + rng.NextDouble() * 900);
        }
    }
}
