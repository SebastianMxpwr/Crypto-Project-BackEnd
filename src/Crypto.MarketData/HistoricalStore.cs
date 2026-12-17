using Crypto.Core;
using Microsoft.Data.Sqlite;

namespace Crypto.MarketData;

public sealed class HistoricalStore
{
    private readonly string _cs;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CryptoPulse", "market.db");

    public HistoricalStore(string? path = null)
    {
        path = Path.GetFullPath(path ?? DefaultPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _cs = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        using var c = Open();
        Exec(c, "CREATE TABLE IF NOT EXISTS candles(symbol TEXT NOT NULL, interval TEXT NOT NULL, open_time INTEGER NOT NULL, " +
                "open REAL NOT NULL, high REAL NOT NULL, low REAL NOT NULL, close REAL NOT NULL, volume REAL NOT NULL, " +
                "PRIMARY KEY(symbol, interval, open_time))");
    }

    private SqliteConnection Open() { var c = new SqliteConnection(_cs); c.Open(); return c; }

    private static void Exec(SqliteConnection c, string sql) { using var cmd = c.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery(); }

    public void Save(string symbol, string interval, IEnumerable<Candle> candles)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT OR REPLACE INTO candles VALUES($s,$i,$t,$o,$h,$l,$c,$v)";
        var p = new[] { "$s", "$i", "$t", "$o", "$h", "$l", "$c", "$v" }.Select(n => cmd.Parameters.Add(new SqliteParameter { ParameterName = n })).ToArray();
        foreach (var k in candles)
        {
            object[] vals = [symbol, interval, k.Time.ToUnixTimeMilliseconds(), k.Open, k.High, k.Low, k.Close, k.Volume];
            for (int j = 0; j < vals.Length; j++) p[j].Value = vals[j];
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public List<Candle> Load(string symbol, string interval, DateTimeOffset? from = null, DateTimeOffset? to = null)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT open_time, open, high, low, close, volume FROM candles WHERE symbol=$s AND interval=$i " +
                          "AND open_time>=$f AND open_time<=$t ORDER BY open_time";
        cmd.Parameters.AddWithValue("$s", symbol);
        cmd.Parameters.AddWithValue("$i", interval);
        cmd.Parameters.AddWithValue("$f", from?.ToUnixTimeMilliseconds() ?? long.MinValue);
        cmd.Parameters.AddWithValue("$t", to?.ToUnixTimeMilliseconds() ?? long.MaxValue);
        var list = new List<Candle>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new Candle(DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(0)), r.GetDouble(1), r.GetDouble(2), r.GetDouble(3), r.GetDouble(4), r.GetDouble(5)));
        return list;
    }

    public (int Count, DateTimeOffset? Last) Stats(string symbol, string interval)
    {
        var (count, _, last) = Range(symbol, interval);
        return (count, last);
    }

    public (int Count, DateTimeOffset? First, DateTimeOffset? Last) Range(string symbol, string interval)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*), MIN(open_time), MAX(open_time) FROM candles WHERE symbol=$s AND interval=$i";
        cmd.Parameters.AddWithValue("$s", symbol);
        cmd.Parameters.AddWithValue("$i", interval);
        using var r = cmd.ExecuteReader();
        r.Read();
        DateTimeOffset? At(int i) => r.IsDBNull(i) ? null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(i));
        return ((int)r.GetInt64(0), At(1), At(2));
    }

    /// <summary>
    /// Incremental download: backfills from `from` up to the first stored candle if `from` is earlier,
    /// then resumes after the last stored candle (or at `from` if none). Returns new candles stored.
    /// </summary>
    public async Task<int> SyncAsync(BinanceKlinesClient client, string symbol, string interval, DateTimeOffset from, CancellationToken ct = default)
    {
        var (before, first, last) = Range(symbol, interval);
        // Before the pair's listing date Binance returns nothing, so this costs one empty request per sync.
        if (first is not null && from < first)
            Save(symbol, interval, await client.GetKlinesAsync(symbol, interval, from, first.Value.AddMilliseconds(-1), ct));
        var start = last is null ? from : last.Value.AddMilliseconds(1);
        Save(symbol, interval, await client.GetKlinesAsync(symbol, interval, start, null, ct));
        return Stats(symbol, interval).Count - before;
    }
}
