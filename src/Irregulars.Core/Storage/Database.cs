using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Irregulars.Core.Events;
using Irregulars.Core.Infrastructure;
using Microsoft.Data.Sqlite;

namespace Irregulars.Core.Storage;

public sealed record StoredEvent(long Id, DateTimeOffset Time, string Type, string Category, string Source, string Summary, string FieldsJson);

public enum LedgerKind { Income, Expense }

public sealed class LedgerEntry
{
    public long Id { get; set; }
    public DateTimeOffset Time { get; set; } = DateTimeOffset.Now;
    public LedgerKind Kind { get; set; }
    public decimal Amount { get; set; }
    public string Category { get; set; } = "Other";
    public string Description { get; set; } = "";
    public string Source { get; set; } = "manual";

    public decimal Signed => Kind == LedgerKind.Income ? Amount : -Amount;
}

public sealed record ObservedPrice(DateTimeOffset Time, string Terminal, string Commodity, string Side, double Price, string Source);

/// <summary>SQLite store for the journal (events), ledger, and prices seen in game.</summary>
public sealed class Database
{
    private readonly string _cs;

    public Database(AppPaths paths) : this(paths.Database) { }

    public Database(string file)
    {
        _cs = new SqliteConnectionStringBuilder { DataSource = file, Cache = SqliteCacheMode.Shared }.ToString();
        Migrate();
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_cs);
        c.Open();
        return c;
    }

    private void Migrate()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS events(
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                ts INTEGER NOT NULL,
                type TEXT NOT NULL,
                category TEXT NOT NULL,
                source TEXT NOT NULL,
                summary TEXT NOT NULL,
                fields TEXT NOT NULL,
                hash TEXT NOT NULL UNIQUE);
            CREATE INDEX IF NOT EXISTS ix_events_ts ON events(ts);
            CREATE TABLE IF NOT EXISTS ledger(
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                ts INTEGER NOT NULL,
                kind TEXT NOT NULL,
                amount REAL NOT NULL,
                category TEXT NOT NULL,
                description TEXT NOT NULL,
                source TEXT NOT NULL,
                hash TEXT UNIQUE);
            CREATE TABLE IF NOT EXISTS observed_prices(
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                ts INTEGER NOT NULL,
                terminal TEXT NOT NULL,
                commodity TEXT NOT NULL,
                side TEXT NOT NULL,
                price REAL NOT NULL,
                source TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_prices ON observed_prices(commodity, terminal, ts);
            """;
        cmd.ExecuteNonQuery();
    }

    /// <summary>Stores the event; duplicates (same raw line/time) are ignored. Returns true if new.</summary>
    public bool InsertEvent(TelemetryEvent e)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT OR IGNORE INTO events(ts, type, category, source, summary, fields, hash)
            VALUES($ts, $type, $cat, $src, $sum, $fields, $hash)
            """;
        var fields = JsonSerializer.Serialize(e.Fields);
        cmd.Parameters.AddWithValue("$ts", e.Timestamp.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$type", e.Type);
        cmd.Parameters.AddWithValue("$cat", e.Category.ToString());
        cmd.Parameters.AddWithValue("$src", e.Source);
        cmd.Parameters.AddWithValue("$sum", e.Summary);
        cmd.Parameters.AddWithValue("$fields", fields);
        cmd.Parameters.AddWithValue("$hash", Hash($"{e.Timestamp.ToUnixTimeMilliseconds()}|{e.Type}|{e.Raw ?? fields}"));
        return cmd.ExecuteNonQuery() > 0;
    }

    public List<StoredEvent> QueryEvents(DateTimeOffset? since = null, string? category = null, string? search = null, int limit = 2000)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        var where = new List<string>();
        if (since is not null)
        {
            where.Add("ts >= $since");
            cmd.Parameters.AddWithValue("$since", since.Value.ToUnixTimeMilliseconds());
        }
        if (!string.IsNullOrEmpty(category))
        {
            where.Add("category = $cat");
            cmd.Parameters.AddWithValue("$cat", category);
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            where.Add("(summary LIKE $q OR type LIKE $q OR fields LIKE $q)");
            cmd.Parameters.AddWithValue("$q", $"%{search}%");
        }
        cmd.CommandText = "SELECT id, ts, type, category, source, summary, fields FROM events"
                          + (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "")
                          + " ORDER BY ts DESC LIMIT $limit";
        cmd.Parameters.AddWithValue("$limit", limit);
        var list = new List<StoredEvent>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new StoredEvent(r.GetInt64(0), DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(1)).ToLocalTime(),
                r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6)));
        return list;
    }

    /// <summary>Adds a ledger entry. Pass a dedupeKey for automatic entries so replays don't double-count.</summary>
    public bool AddLedger(LedgerEntry e, string? dedupeKey = null)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT OR IGNORE INTO ledger(ts, kind, amount, category, description, source, hash)
            VALUES($ts, $kind, $amt, $cat, $desc, $src, $hash)
            """;
        cmd.Parameters.AddWithValue("$ts", e.Time.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$kind", e.Kind.ToString());
        cmd.Parameters.AddWithValue("$amt", (double)e.Amount);
        cmd.Parameters.AddWithValue("$cat", e.Category);
        cmd.Parameters.AddWithValue("$desc", e.Description);
        cmd.Parameters.AddWithValue("$src", e.Source);
        cmd.Parameters.AddWithValue("$hash", dedupeKey is null ? DBNull.Value : Hash(dedupeKey));
        return cmd.ExecuteNonQuery() > 0;
    }

    /// <summary>Saves edits to an existing entry (description, category, amount, type). Time and source stay as recorded.</summary>
    public void UpdateLedger(LedgerEntry e)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE ledger SET kind = $kind, amount = $amt, category = $cat, description = $desc WHERE id = $id";
        cmd.Parameters.AddWithValue("$kind", e.Kind.ToString());
        cmd.Parameters.AddWithValue("$amt", (double)e.Amount);
        cmd.Parameters.AddWithValue("$cat", e.Category);
        cmd.Parameters.AddWithValue("$desc", e.Description);
        cmd.Parameters.AddWithValue("$id", e.Id);
        cmd.ExecuteNonQuery();
    }

    public void DeleteLedger(long id)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM ledger WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public List<LedgerEntry> QueryLedger(DateTimeOffset? since = null)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, ts, kind, amount, category, description, source FROM ledger"
                          + (since is null ? "" : " WHERE ts >= $since") + " ORDER BY ts DESC";
        if (since is not null) cmd.Parameters.AddWithValue("$since", since.Value.ToUnixTimeMilliseconds());
        var list = new List<LedgerEntry>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new LedgerEntry
            {
                Id = r.GetInt64(0),
                Time = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(1)).ToLocalTime(),
                Kind = Enum.Parse<LedgerKind>(r.GetString(2)),
                Amount = (decimal)r.GetDouble(3),
                Category = r.GetString(4),
                Description = r.GetString(5),
                Source = r.GetString(6)
            });
        return list;
    }

    public void AddObservedPrice(ObservedPrice p)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO observed_prices(ts, terminal, commodity, side, price, source)
            VALUES($ts, $t, $c, $s, $p, $src)
            """;
        cmd.Parameters.AddWithValue("$ts", p.Time.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$t", p.Terminal);
        cmd.Parameters.AddWithValue("$c", p.Commodity);
        cmd.Parameters.AddWithValue("$s", p.Side);
        cmd.Parameters.AddWithValue("$p", p.Price);
        cmd.Parameters.AddWithValue("$src", p.Source);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Latest observation per (terminal, commodity, side) since the given time.</summary>
    public List<ObservedPrice> LatestObservedPrices(DateTimeOffset since)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT o.ts, o.terminal, o.commodity, o.side, o.price, o.source FROM observed_prices o
            JOIN (SELECT terminal, commodity, side, MAX(ts) AS mts FROM observed_prices WHERE ts >= $since
                  GROUP BY terminal, commodity, side) m
              ON o.terminal = m.terminal AND o.commodity = m.commodity AND o.side = m.side AND o.ts = m.mts
            """;
        cmd.Parameters.AddWithValue("$since", since.ToUnixTimeMilliseconds());
        var list = new List<ObservedPrice>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new ObservedPrice(DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(0)).ToLocalTime(),
                r.GetString(1), r.GetString(2), r.GetString(3), r.GetDouble(4), r.GetString(5)));
        return list;
    }

    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..32];
}
