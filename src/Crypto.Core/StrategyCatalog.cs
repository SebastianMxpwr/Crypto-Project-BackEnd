using System.Globalization;

namespace Crypto.Core;

public record StrategyParam(string Key, string Label, double Min, double Max, double Step, double Default);
public record StrategyInfo(string Id, string Name, string Description, StrategyParam[] Params);

/// <summary>The strategies the bot offers: their parameters, validation, construction and walk-forward grids.</summary>
public static class StrategyCatalog
{
    public static readonly IReadOnlyList<StrategyInfo> All =
    [
        new("sma-cross", "Cruce de medias", "Compra cuando la media rápida cruza hacia arriba la lenta y vende cuando cruza hacia abajo.",
        [
            new("fast", "Media rápida", 2, 200, 1, 20),
            new("slow", "Media lenta", 3, 500, 1, 50),
        ]),
        new("mean-reversion", "Reversión a la media (Bollinger)", "Compra cuando el precio cae mucho por debajo de su media y vende cuando regresa a ella.",
        [
            new("lookback", "Periodo", 5, 200, 1, 20),
            new("entryZ", "Entrada (desv. bajo la media)", 0.5, 4, 0.1, 2),
            new("exitZ", "Salida (z)", -1, 2, 0.1, 0),
        ]),
        new("breakout", "Ruptura (Donchian)", "Compra cuando el precio supera el máximo de las últimas N velas y vende cuando pierde el mínimo de las últimas M.",
        [
            new("entryN", "Máximo de N velas", 5, 200, 1, 20),
            new("exitN", "Mínimo de N velas", 2, 200, 1, 10),
        ]),
    ];

    // Walk-forward grids (fixed by design; the regime filter is not optimized).
    public static IReadOnlyList<IReadOnlyDictionary<string, double>> Grid(string id) => id switch
    {
        "sma-cross" => [.. from f in new[] { 10, 20, 30 } from s in new[] { 50, 100, 150 } select P(("fast", f), ("slow", s))],
        "mean-reversion" => [.. from l in new[] { 20, 50 } from z in new[] { 1.5, 2, 2.5 } select P(("lookback", l), ("entryZ", z), ("exitZ", 0))],
        "breakout" => [P(("entryN", 20), ("exitN", 10)), P(("entryN", 55), ("exitN", 10)), P(("entryN", 55), ("exitN", 20))],
        _ => throw Unknown(id),
    };

    public static RegimeKind RegimeOf(string id) => id == "mean-reversion" ? RegimeKind.Range : RegimeKind.Trend;

    public static StrategyInfo Info(string id) => All.FirstOrDefault(s => s.Id == id) ?? throw Unknown(id);

    /// <summary>Validated parameters with defaults filled in. ArgumentException (Spanish) on unknown keys, range or rule violations.</summary>
    public static Dictionary<string, double> Resolve(string id, IReadOnlyDictionary<string, double>? given)
    {
        var info = Info(id);
        foreach (var k in given?.Keys ?? [])
            if (info.Params.All(p => p.Key != k)) throw new ArgumentException($"Parámetro desconocido para {info.Name}: {k}");
        var r = new Dictionary<string, double>();
        foreach (var p in info.Params)
        {
            double v = given is not null && given.TryGetValue(p.Key, out var x) ? x : p.Default;
            if (double.IsNaN(v) || v < p.Min || v > p.Max)
                throw new ArgumentException($"{p.Label} debe estar entre {Fmt(p.Min)} y {Fmt(p.Max)}");
            if (p.Step >= 1 && v != Math.Round(v)) throw new ArgumentException($"{p.Label} debe ser un número entero");
            r[p.Key] = v;
        }
        switch (id)
        {
            case "sma-cross" when r["fast"] >= r["slow"]: throw new ArgumentException("La media rápida debe ser menor que la lenta");
            case "mean-reversion" when r["exitZ"] <= -r["entryZ"]: throw new ArgumentException("La salida (z) debe ser mayor que menos la entrada");
            case "breakout" when r["exitN"] >= r["entryN"]: throw new ArgumentException("El mínimo de N velas debe ser menor que el máximo de N velas");
        }
        return r;
    }

    public static IStrategy Create(string id, IReadOnlyDictionary<string, double>? given, bool regimeFilter = false)
    {
        var p = Resolve(id, given);
        IStrategy s = id switch
        {
            "sma-cross" => new SmaCrossStrategy((int)p["fast"], (int)p["slow"]),
            "mean-reversion" => new MeanReversionStrategy((int)p["lookback"], p["entryZ"], p["exitZ"]),
            _ => new BreakoutStrategy((int)p["entryN"], (int)p["exitN"]),
        };
        return regimeFilter ? new RegimeFilter(s, RegimeOf(id)) : s;
    }

    private static IReadOnlyDictionary<string, double> P(params (string, double)[] kv) => kv.ToDictionary(x => x.Item1, x => x.Item2);
    private static string Fmt(double d) => d.ToString("0.##", CultureInfo.InvariantCulture);
    private static ArgumentException Unknown(string id) => new($"Estrategia desconocida: {id}");
}
