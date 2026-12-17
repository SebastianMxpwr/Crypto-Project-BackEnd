using System.Globalization;
using Crypto.Backtest;
using Crypto.Core;
using Crypto.MarketData;

Console.OutputEncoding = System.Text.Encoding.UTF8;
var opts = new Dictionary<string, int> { ["--seed"] = 42, ["--candles"] = 5000, ["--fast"] = 20, ["--slow"] = 50 };
for (int i = 0; i < args.Length; i += 2)
{
    if (!opts.ContainsKey(args[i]) || i + 1 >= args.Length || !int.TryParse(args[i + 1], out var v) || v < 1)
    {
        Console.Error.WriteLine("Uso: --seed N --candles N --fast N --slow N (enteros positivos)");
        return 1;
    }
    opts[args[i]] = v;
}

var candles = new SyntheticFeed(opts["--seed"]).Generate(opts["--candles"]);
var strategy = new SmaCrossStrategy(opts["--fast"], opts["--slow"]);
var r = BacktestEngine.Run(candles, strategy, new RiskSettings(), new SimulatedBroker());
var m = r.Metrics;
var ci = CultureInfo.InvariantCulture;

Console.WriteLine($"CryptoPulse - backtest ({strategy.Name}, semilla {opts["--seed"]}, {opts["--candles"]} velas de 1h)");
Console.WriteLine(new string('-', 46));
void Row(string k, string v) => Console.WriteLine($"{k,-28}{v,18}");
Row("Retorno total", m.TotalReturnPct.ToString("F2", ci) + " %");
Row("Retorno comprar y mantener", m.BuyHoldReturnPct.ToString("F2", ci) + " %");
Row("Caída máxima", m.MaxDrawdownPct.ToString("F2", ci) + " %");
Row("Sharpe", m.Sharpe.ToString("F2", ci));
Row("Operaciones", m.Trades.ToString(ci));
Row("% ganadoras", m.WinRatePct.ToString("F1", ci) + " %");
Row("Factor de beneficio", m.ProfitFactor?.ToString("F2", ci) ?? "n/d");
Row("Comisiones pagadas", m.FeesPaid.ToString("F2", ci));
Row("Freno de emergencia", m.KillSwitchTriggered ? "ACTIVADO " + r.KillSwitchTime!.Value.ToString("yyyy-MM-dd HH:mm", ci) : "no");
Console.WriteLine(new string('-', 46));
Console.WriteLine("Simulación educativa. No es asesoría financiera.");
return 0;
