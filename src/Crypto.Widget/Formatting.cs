using System.Globalization;

namespace Crypto.Widget;

public static class Formatting
{
    private static readonly CultureInfo C = CultureInfo.GetCultureInfo("en-US");

    /// <summary>Sub-dollar coins need more decimals to be readable.</summary>
    public static string Price(decimal usd) => usd.ToString(usd >= 1 ? "C2" : "C4", C);

    public static string Money(double usd) => usd.ToString("C2", C);

    /// <summary>Signed, so it reads without color: "+1.50%". Null becomes a dash.</summary>
    public static string Pct(double? pct) => pct is null ? "—" : pct.Value.ToString("+0.00;-0.00;0.00", C) + "%";

    public static string Arrow(double? pct) => pct switch { null => "", > 0 => "▲", < 0 => "▼", _ => "" };

    public static string Change(double? pct) => pct is null ? "—" : $"{Arrow(pct)} {Pct(pct)}".Trim();

    public static string Fx(decimal rate) => rate.ToString("F4", C);

    public static string BotState(string state) => state switch
    {
        "running" => "En marcha",
        "killed" => "Detenido (límite diario)",
        _ => "Detenido",
    };
}
