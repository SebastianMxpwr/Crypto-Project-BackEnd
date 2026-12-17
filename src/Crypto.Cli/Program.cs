using System.Globalization;
using System.Text.Json;
using Crypto.Backtest;
using Crypto.Core;
using Crypto.MarketData;

Console.OutputEncoding = System.Text.Encoding.UTF8;
var ci = CultureInfo.InvariantCulture;
const string Usage = """
    Uso:
      download --symbol BTCUSDT --interval 1h --from 2022-01-01 [--db ruta]
      backtest --source synthetic|db [--seed 42 --candles 5000] [--symbol --interval --from --to] [--fast 20 --slow 50]
               [--strategy sma-cross|mean-reversion|breakout] [--param clave=valor ...] [--regime] [--db ruta]
      walkforward --symbol BTCUSDT --interval 1h [--train 4320 --test 720] [--from --to] [--strategy ...] [--regime] [--json reporte.json] [--db ruta]
      compare --symbol BTCUSDT --interval 1h [--until AAAA-MM-DD] [--include-holdout] [--from --train --test] [--db ruta]
      (sin subcomando = backtest con datos sintéticos)
    """;

string cmd = args.Length > 0 && !args[0].StartsWith("--") ? args[0] : "backtest";
var rest = args.Skip(args.Length > 0 && !args[0].StartsWith("--") ? 1 : 0).ToArray();
var o = new Dictionary<string, string>();
var pars = new Dictionary<string, double>();
for (int i = 0; i < rest.Length; i++)
{
    if (rest[i] is "--regime" or "--include-holdout") { o[rest[i]] = "1"; continue; }
    if (!rest[i].StartsWith("--") || i + 1 >= rest.Length) return Fail($"Argumento no válido: {rest[i]}");
    if (rest[i] == "--param")
    {
        var kv = rest[++i].Split('=');
        if (kv.Length != 2 || !double.TryParse(kv[1], NumberStyles.Float, ci, out var pv)) return Fail($"--param debe ser clave=valor, no {rest[i]}");
        pars[kv[0]] = pv;
    }
    else o[rest[i]] = rest[++i];
}

try
{
    return cmd switch
    {
        "download" => await Download(),
        "backtest" => Backtest(),
        "walkforward" => WalkForwardCmd(),
        "compare" => CompareCmd(),
        _ => Fail($"Subcomando desconocido: {cmd}"),
    };
}
catch (HttpRequestException e) { return Fail($"Error de red al consultar Binance: {e.Message}"); }
catch (TaskCanceledException) { return Fail("La consulta a Binance tardó demasiado (tiempo agotado)."); }
catch (Exception e) when (e is ArgumentException or FormatException) { return Fail(e.Message); }

static int Fail(string msg)
{
    Console.Error.WriteLine(msg);
    Console.Error.WriteLine();
    Console.Error.WriteLine(Usage);
    return 1;
}

string Str(string k, string def) => o.TryGetValue(k, out var v) ? v : def;
int Int(string k, int def)
{
    if (!o.TryGetValue(k, out var v)) return def;
    return int.TryParse(v, out var n) && n > 0 ? n : throw new ArgumentException($"{k} debe ser un entero positivo.");
}
DateTimeOffset? Date(string k) => !o.TryGetValue(k, out var v) ? null
    : DateTimeOffset.TryParse(v, ci, DateTimeStyles.AssumeUniversal, out var d) ? d : throw new ArgumentException($"{k}: fecha no válida (usa AAAA-MM-DD).");
HistoricalStore Store() => new(o.GetValueOrDefault("--db"));

async Task<int> Download()
{
    string symbol = Str("--symbol", "BTCUSDT").ToUpperInvariant(), interval = Str("--interval", "1h");
    var from = Date("--from") ?? throw new ArgumentException("Falta --from AAAA-MM-DD.");
    Intervals.CandlesPerYear(interval); // validates the interval
    var store = Store();
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    int added = await store.SyncAsync(new BinanceKlinesClient(http), symbol, interval, from);
    var (count, last) = store.Stats(symbol, interval);
    var all = store.Load(symbol, interval);
    Console.WriteLine($"{added} velas nuevas. Guardadas: {count} ({symbol} {interval}), de {all.FirstOrDefault()?.Time:yyyy-MM-dd HH:mm} a {last:yyyy-MM-dd HH:mm} UTC.");
    return 0;
}

List<Candle> LoadDb(string symbol, string interval)
{
    var c = Store().Load(symbol, interval, Date("--from"), Date("--to"));
    if (c.Count == 0) throw new ArgumentException($"No hay velas de {symbol} {interval} en la base. Corre primero: download --symbol {symbol} --interval {interval} --from AAAA-MM-DD");
    return c;
}

int Backtest()
{
    string source = Str("--source", "synthetic"), symbol = Str("--symbol", "BTCUSDT").ToUpperInvariant(), interval = Str("--interval", "1h");
    int fast = Int("--fast", 20), slow = Int("--slow", 50);
    string label;
    IReadOnlyList<Candle> candles;
    if (source == "synthetic")
    {
        int seed = Int("--seed", 42), n = Int("--candles", 5000);
        candles = new SyntheticFeed(seed).Generate(n);
        label = $"semilla {seed}, {n} velas de 1h";
        interval = "1h";
    }
    else if (source == "db") { candles = LoadDb(symbol, interval); label = $"{symbol} {interval}, {candles.Count} velas reales"; }
    else return Fail("--source debe ser synthetic o db.");

    var strategy = MakeStrategy(fast, slow);
    var r = BacktestEngine.Run(candles, strategy, new RiskSettings(), new SimulatedBroker(), candlesPerYear: Intervals.CandlesPerYear(interval));
    var m = r.Metrics;
    Console.WriteLine($"CryptoPulse - backtest ({strategy.Name}, {label})");
    Console.WriteLine(new string('-', 46));
    PrintMetrics(m, r.KillSwitchTime);
    Console.WriteLine(new string('-', 46));
    Console.WriteLine("Simulación educativa. No es asesoría financiera.");
    return 0;
}

// --fast/--slow stay as shortcuts for sma-cross; --param wins over them.
IStrategy MakeStrategy(int fast = 20, int slow = 50)
{
    string id = Str("--strategy", "sma-cross");
    var p = new Dictionary<string, double>();
    if (id == "sma-cross") { p["fast"] = fast; p["slow"] = slow; }
    foreach (var (k, v) in pars) p[k] = v;
    return StrategyCatalog.Create(id, p, o.ContainsKey("--regime"));
}

void Row(string k, string v) => Console.WriteLine($"{k,-28}{v,18}");
void PrintMetrics(Metrics m, DateTimeOffset? kill)
{
    Row("Retorno total", m.TotalReturnPct.ToString("F2", ci) + " %");
    Row("Retorno comprar y mantener", m.BuyHoldReturnPct.ToString("F2", ci) + " %");
    Row("Caída máxima", m.MaxDrawdownPct.ToString("F2", ci) + " %");
    Row("Sharpe", m.Sharpe.ToString("F2", ci));
    Row("Operaciones", m.Trades.ToString(ci));
    Row("% ganadoras", m.WinRatePct.ToString("F1", ci) + " %");
    Row("Factor de beneficio", m.ProfitFactor?.ToString("F2", ci) ?? "n/d");
    Row("Comisiones pagadas", m.FeesPaid.ToString("F2", ci));
    Row("Freno de emergencia", m.KillSwitchTriggered ? "ACTIVADO" + (kill is null ? "" : " " + kill.Value.ToString("yyyy-MM-dd HH:mm", ci)) : "no");
}

int WalkForwardCmd()
{
    string symbol = Str("--symbol", "BTCUSDT").ToUpperInvariant(), interval = Str("--interval", "1h");
    int train = Int("--train", 4320), test = Int("--test", 720);
    var candles = LoadDb(symbol, interval);
    if (candles.Count < train + test) throw new ArgumentException($"Hay {candles.Count} velas; se necesitan al menos {train + test} (train + test).");
    string id = Str("--strategy", "sma-cross");
    bool regime = o.ContainsKey("--regime");
    StrategyCatalog.Info(id); // validates the id
    var res = WalkForward.Run(candles, train, test, new RiskSettings(), new SimulatedBroker(), StrategyCatalog.Grid(id),
        p => StrategyCatalog.Create(id, p, regime), candlesPerYear: Intervals.CandlesPerYear(interval));

    Console.WriteLine($"CryptoPulse - walk-forward ({symbol} {interval}, {StrategyCatalog.Info(id).Name}{(regime ? " + filtro de régimen" : "")}, train {train} / test {test} velas)");
    Console.WriteLine($"{"#",3} {"Prueba desde",-16} {"hasta",-16} {"Params",-24} {"Sharpe tr.",10} {"Ret. test",10} {"Ops",4} {"Freno",5}");
    foreach (var w in res.Windows)
        Console.WriteLine($"{w.Index,3} {w.TestFrom:yyyy-MM-dd HH:mm} {w.TestTo:yyyy-MM-dd HH:mm} " +
            $"{(w.Params is null ? "sin op." : string.Join(" ", w.Params.Select(kv => $"{kv.Key}={kv.Value.ToString("0.##", ci)}"))),-24} " +
            $"{w.TrainSharpe?.ToString("F2", ci) ?? "n/d",10} {w.TestReturnPct.ToString("F2", ci) + " %",10} {w.TestTrades,4} {(w.KillSwitch ? "SI" : "no"),5}");
    Console.WriteLine(new string('-', 46));
    Console.WriteLine("Resumen fuera de muestra (curva concatenada)");
    PrintMetrics(res.OutOfSample, null);
    Console.WriteLine(new string('-', 46));
    Console.WriteLine("Simulación educativa. No es asesoría financiera.");
    Console.WriteLine("Resultado fuera de muestra; con comisiones y slippage.");
    if (o.TryGetValue("--json", out var path))
    {
        File.WriteAllText(path, JsonSerializer.Serialize(res, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Reporte JSON: {path}");
    }
    return 0;
}

int CompareCmd()
{
    string symbol = Str("--symbol", "BTCUSDT").ToUpperInvariant(), interval = Str("--interval", "1h");
    var (dTrain, dTest) = Compare.DefaultWindows(interval);
    int train = Int("--train", dTrain), test = Int("--test", dTest);
    var all = Store().Load(symbol, interval, Date("--from"));
    if (all.Count == 0) throw new ArgumentException($"No hay velas de {symbol} {interval} en la base. Corre primero: download --symbol {symbol} --interval {interval} --from AAAA-MM-DD");
    DateTimeOffset? until = o.ContainsKey("--include-holdout") ? null : Date("--until") ?? DateTimeOffset.UtcNow.AddDays(-365);
    var res = Compare.Run(all, until, train, test, new RiskSettings(), new SimulatedBroker(), 10_000, Intervals.CandlesPerYear(interval))
        ?? throw new ArgumentException($"No hay suficientes velas antes de {until:yyyy-MM-dd} para una ventana de {train} + {test}.");

    Console.WriteLine($"CryptoPulse - comparación walk-forward ({symbol} {interval}, train {train} / test {test}, {res.Windows} ventanas, {res.From:yyyy-MM-dd} a {res.To:yyyy-MM-dd})");
    Console.WriteLine($"{"Estrategia",-34} {"Filtro",-6} {"Retorno",9} {"Caída máx.",11} {"Sharpe",7} {"Ops",5} {"%gan.",6} {"F.benef.",8}");
    foreach (var r in res.Rows)
        Console.WriteLine($"{r.Name,-34} {(r.RegimeFilter ? "si" : "no"),-6} {r.Metrics.TotalReturnPct.ToString("F2", ci) + " %",9} " +
            $"{r.Metrics.MaxDrawdownPct.ToString("F2", ci) + " %",11} {r.Metrics.Sharpe.ToString("F2", ci),7} {r.Metrics.Trades,5} " +
            $"{r.Metrics.WinRatePct.ToString("F1", ci),6} {r.Metrics.ProfitFactor?.ToString("F2", ci) ?? "n/d",8}");
    Console.WriteLine($"{"Comprar y mantener (mismo tramo)",-34} {"",-6} {res.BuyHoldReturnPct.ToString("F2", ci) + " %",9}");
    Console.WriteLine(new string('-', 46));
    Console.WriteLine("Simulación educativa. No es asesoría financiera. Fuera de muestra; con comisiones y slippage.");
    Console.WriteLine(res.Note);
    return 0;
}
