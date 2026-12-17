using System.Globalization;
using Crypto.Core;
using Microsoft.Data.Sqlite;

namespace Crypto.MarketData;

/// <summary>User data (manual portfolio trades). Unlike market.db this is not a cache.</summary>
public sealed class PortfolioStore
{
    private readonly string _cs;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CryptoPulse", "portfolio.db");

    public PortfolioStore(string? path = null)
    {
        path = Path.GetFullPath(path ?? DefaultPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _cs = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "CREATE TABLE IF NOT EXISTS trades(id INTEGER PRIMARY KEY AUTOINCREMENT, coin_id TEXT NOT NULL, " +
                          "side TEXT NOT NULL, quantity TEXT NOT NULL, price_usd TEXT NOT NULL, executed_at INTEGER NOT NULL)";
        cmd.ExecuteNonQuery();
    }

    private SqliteConnection Open() { var c = new SqliteConnection(_cs); c.Open(); return c; }

    /// <summary>Most recent first.</summary>
    public List<PortfolioTrade> List()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, coin_id, side, quantity, price_usd, executed_at FROM trades ORDER BY executed_at DESC, id DESC";
        var list = new List<PortfolioTrade>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new PortfolioTrade(r.GetInt64(0), r.GetString(1), r.GetString(2),
                decimal.Parse(r.GetString(3), CultureInfo.InvariantCulture), decimal.Parse(r.GetString(4), CultureInfo.InvariantCulture),
                DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(5))));
        return list;
    }

    /// <summary>Inserts the trade (its Id is ignored) and returns it with the assigned Id.</summary>
    public PortfolioTrade Add(PortfolioTrade t)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO trades(coin_id, side, quantity, price_usd, executed_at) VALUES($c,$s,$q,$p,$t); SELECT last_insert_rowid()";
        cmd.Parameters.AddWithValue("$c", t.CoinId);
        cmd.Parameters.AddWithValue("$s", t.Side);
        cmd.Parameters.AddWithValue("$q", t.Quantity.ToString(CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$p", t.PriceUsd.ToString(CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$t", t.ExecutedAt.ToUnixTimeMilliseconds());
        return t with { Id = (long)cmd.ExecuteScalar()!, ExecutedAt = DateTimeOffset.FromUnixTimeMilliseconds(t.ExecutedAt.ToUnixTimeMilliseconds()) };
    }

    public bool Delete(long id)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM trades WHERE id=$i";
        cmd.Parameters.AddWithValue("$i", id);
        return cmd.ExecuteNonQuery() > 0;
    }
}
