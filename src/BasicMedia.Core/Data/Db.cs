using System.Data;
using System.Globalization;
using Dapper;
using Microsoft.Data.Sqlite;

namespace BasicMedia.Core.Data;

/// <summary>
/// SQLite connection factory + migrations. One file (<c>library.db</c>) next to the app.
/// Every call opens a short-lived pooled connection; WAL keeps readers and the writer apart.
/// </summary>
public sealed class Db
{
    private readonly string _cs;

    static Db()
    {
        DefaultTypeMap.MatchNamesWithUnderscores = true; // created_at -> CreatedAt
        SqlMapper.AddTypeHandler(new BoolHandler());
    }

    public string FilePath { get; }

    public Db(string filePath)
    {
        FilePath = filePath;
        _cs = new SqliteConnectionStringBuilder
        {
            DataSource = filePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            ForeignKeys = true,
            Pooling = true,
            DefaultTimeout = 30,
        }.ToString();
    }

    public SqliteConnection Open()
    {
        var c = new SqliteConnection(_cs);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA busy_timeout=5000; PRAGMA synchronous=NORMAL;";
        cmd.ExecuteNonQuery();
        return c;
    }

    /// <summary>Apply every schema step newer than the file's user_version.</summary>
    public void Migrate()
    {
        using var c = Open();
        c.Execute("PRAGMA journal_mode=WAL;");
        var version = c.ExecuteScalar<long>("PRAGMA user_version;");
        for (var v = (int)version; v < Schema.Steps.Length; v++)
        {
            using var tx = c.BeginTransaction();
            c.Execute(Schema.Steps[v], transaction: tx);
            c.Execute($"PRAGMA user_version = {v + 1};", transaction: tx);
            tx.Commit();
        }
    }

    public T Tx<T>(Func<SqliteConnection, SqliteTransaction, T> work)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        var r = work(c, tx);
        tx.Commit();
        return r;
    }

    public void Tx(Action<SqliteConnection, SqliteTransaction> work) => Tx((c, t) => { work(c, t); return 0; });

    public static string Now() => DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>SQLite stores booleans as INTEGER; map both ways explicitly.</summary>
    private sealed class BoolHandler : SqlMapper.TypeHandler<bool>
    {
        public override void SetValue(IDbDataParameter parameter, bool value) { parameter.DbType = DbType.Int64; parameter.Value = value ? 1L : 0L; }
        public override bool Parse(object value) => value switch
        {
            bool b => b,
            long l => l != 0,
            int i => i != 0,
            string s => s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase),
            _ => Convert.ToInt64(value, CultureInfo.InvariantCulture) != 0,
        };
    }
}

/// <summary>Timestamp helpers: the DB stores ISO-8601 UTC text, never culture-formatted dates.</summary>
public static class Iso
{
    public static DateTime? Parse(string? s) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)
            ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : null;

    public static DateTime? Local(string? s) => Parse(s)?.ToLocalTime();

    /// <summary>"3 min ago", "yesterday", "12 Mar" — short relative time for the UI.</summary>
    public static string Ago(string? s)
    {
        var d = Parse(s);
        if (d is null) return "";
        var span = DateTime.UtcNow - d.Value;
        if (span.TotalSeconds < 60) return "just now";
        if (span.TotalMinutes < 60) return $"{(int)span.TotalMinutes} min ago";
        if (span.TotalHours < 24) return $"{(int)span.TotalHours} h ago";
        if (span.TotalDays < 2) return "yesterday";
        if (span.TotalDays < 30) return $"{(int)span.TotalDays} days ago";
        return d.Value.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture);
    }
}
