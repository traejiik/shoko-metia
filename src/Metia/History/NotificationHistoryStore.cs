using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Metia.Notifications;

namespace Metia.History;

// The host provides SQLite. Use a separate database so recovery never changes Shoko's own data.
internal sealed class NotificationHistoryStore : IDisposable
{
    private readonly object _gate = new();
    private readonly ILogger<NotificationHistoryStore> _logger;
    private readonly SqliteConnection _connection;
    private readonly TimeProvider _clock;
    private bool _available;

    internal NotificationHistoryStore(string path, ILogger<NotificationHistoryStore> logger, TimeProvider? clock = null)
    {
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Pooling = false, ForeignKeys = true, DefaultTimeout = 3,
        }.ToString());
        try
        {
            if (path != ":memory:")
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            _connection.Open();
            using var command = _connection.CreateCommand();
            command.CommandText = "PRAGMA quick_check";
            if (command.ExecuteScalar() as string != "ok")
                throw new InvalidDataException();

            command.CommandText = "PRAGMA user_version";
            var version = (long)command.ExecuteScalar()!;
            if (version > 2)
                throw new InvalidDataException();

            // Connection-local ownership never survives a restart. Keeping it
            // here makes promotion and rollback atomic with observation updates.
            command.CommandText = """
                PRAGMA temp_store=MEMORY;
                CREATE TEMP TABLE pending(
                    owner TEXT PRIMARY KEY, subject TEXT NOT NULL, generation INTEGER NOT NULL,
                    destination TEXT NOT NULL, thread TEXT NOT NULL, kind TEXT NOT NULL, allow_repeat INTEGER NOT NULL);
                CREATE UNIQUE INDEX temp.pending_key ON pending(subject,generation,destination,thread,kind) WHERE allow_repeat=0;
                """;
            command.ExecuteNonQuery();
            using var transaction = _connection.BeginTransaction();
            command.Transaction = transaction;
            if (version == 0)
            {
                command.CommandText = "CREATE TABLE metadata(name TEXT PRIMARY KEY, value INTEGER NOT NULL)";
                command.ExecuteNonQuery();
            }
            if (version < 2)
            {
                command.CommandText = """
                    CREATE TABLE observations(
                        subject TEXT PRIMARY KEY, state TEXT NOT NULL, fingerprint TEXT,
                        generation INTEGER NOT NULL, eligible INTEGER NOT NULL);
                    CREATE TABLE aliases(local TEXT PRIMARY KEY, video TEXT NOT NULL);
                    CREATE TABLE files(file TEXT PRIMARY KEY, video TEXT NOT NULL);
                    CREATE INDEX files_by_video ON files(video);
                    CREATE TABLE receipts(
                        subject TEXT NOT NULL REFERENCES observations(subject) ON UPDATE CASCADE ON DELETE CASCADE,
                        generation INTEGER NOT NULL, destination TEXT NOT NULL, thread TEXT NOT NULL,
                        kind TEXT NOT NULL, sent INTEGER NOT NULL, expires INTEGER,
                        PRIMARY KEY(subject, generation, destination, thread, kind)) WITHOUT ROWID;
                    CREATE INDEX expiry ON receipts(expires) WHERE expires IS NOT NULL;
                    PRAGMA user_version=2;
                    """;
                command.ExecuteNonQuery();
            }
            // SQLite quick_check covers structural corruption but a valid SQLite
            // file can still lack tables or columns required by this schema.
            command.CommandText = """
                SELECT o.subject,o.state,o.fingerprint,o.generation,o.eligible,
                       a.local,a.video,f.file,f.video,r.subject,r.generation,
                       r.destination,r.thread,r.kind,r.sent,r.expires
                FROM observations o, aliases a, files f, receipts r LIMIT 0
                """;
            command.ExecuteScalar();
            // Exercise the write path even for an existing database mounted read-only.
            command.CommandText = "INSERT OR REPLACE INTO metadata VALUES('schema',2)";
            command.ExecuteNonQuery();
            transaction.Commit();
            _available = true;
            _logger.LogInformation("Metia notification history ready (SQLite schema 2).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or InvalidDataException)
        {
            Protect(ex);
        }
    }

    internal static NotificationHistoryStore OpenConfigured(string path, bool remember, ILogger<NotificationHistoryStore> logger, TimeProvider clock)
    {
        if (!remember)
        {
            using var disk = new NotificationHistoryStore(path, logger, clock);
            if (disk.IsAvailable)
                disk.Run(s => s.Execute("INSERT OR REPLACE INTO metadata VALUES('session_only',1)"));
            return new NotificationHistoryStore(":memory:", logger, clock);
        }

        var history = new NotificationHistoryStore(path, logger, clock);
        if (history.IsAvailable)
            history.Run(s =>
            {
                if (s.Scalar("SELECT value FROM metadata WHERE name='session_only'") is 1L)
                    Reset(s, clock.GetUtcNow());
                return 0;
            });
        return history;
    }

    internal static void Reset(Session s, DateTimeOffset boundary)
    {
        s.Execute("DELETE FROM pending; DELETE FROM observations; DELETE FROM files; DELETE FROM aliases; DELETE FROM metadata WHERE name<>'schema'");
        s.Execute("INSERT INTO metadata VALUES('epoch',@p0),('rebuild',@p0)", boundary.ToUnixTimeMilliseconds());
    }

    internal bool IsSessionOnly => _connection.DataSource == ":memory:";

    internal bool IsAvailable { get { lock (_gate) return _available; } }

    private void Protect(Exception error)
    {
        _available = false;
        _connection.Close();
        _logger.LogWarning("Metia history unavailable. Baseline protection active. Error={Error} code={Code}",
            error.GetType().Name, (error as SqliteException)?.SqliteErrorCode);
    }

    // One writer, including alias promotion, state changes and receipt invalidation.
    internal T Run<T>(Func<Session, T> action, bool write = true)
    {
        lock (_gate)
        {
            if (!_available)
                throw new InvalidOperationException("Metia history requires protected recovery.");
            try
            {
                using var transaction = write ? _connection.BeginTransaction() : null;
                var result = action(new Session(_connection, transaction));
                transaction?.Commit();
                return result;
            }
            catch (Exception ex) when (ex is SqliteException or InvalidDataException)
            {
                Protect(ex);
                throw new InvalidOperationException("Metia history requires protected recovery.");
            }
        }
    }

    internal sealed class Session(SqliteConnection connection, SqliteTransaction? transaction)
    {
        internal SqliteCommand Command(string sql, params object?[] values)
        {
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            for (var i = 0; i < values.Length; i++)
                command.Parameters.AddWithValue($"@p{i}", values[i] ?? DBNull.Value);
            return command;
        }

        internal object? Scalar(string sql, params object?[] values)
        {
            using var command = Command(sql, values);
            return command.ExecuteScalar();
        }

        internal int Execute(string sql, params object?[] values)
        {
            using var command = Command(sql, values);
            return command.ExecuteNonQuery();
        }
    }

    internal long Count => Run(s => (long)s.Scalar("SELECT COUNT(*) FROM observations")!, false);

    internal DateTimeOffset? BaselineEpoch => Run(s =>
        FromMilliseconds(s.Scalar("SELECT value FROM metadata WHERE name='epoch'")), false);

    internal void SetBaselineEpoch(DateTimeOffset epoch) =>
        Run(s => s.Execute("INSERT OR IGNORE INTO metadata VALUES('epoch',@p0)", epoch.ToUnixTimeMilliseconds()));

    internal string? VideoForFile(string file) =>
        Run(s => s.Scalar("SELECT video FROM files WHERE file=@p0", file) as string, false);

    private static DateTimeOffset? FromMilliseconds(object? value) =>
        value is long ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;

    internal DateTimeOffset? LastDelivered(DeliveryKey key) => Run(s => LastDelivered(s, key), false);

    internal DateTimeOffset? LastDelivered(Session s, DeliveryKey key, bool includeExpired = false) => FromMilliseconds(s.Scalar("""
        SELECT sent FROM receipts WHERE subject=@p0 AND generation=@p1 AND destination=@p2 AND thread=@p3 AND kind=@p4
            AND (@p6 OR expires IS NULL OR expires>@p5)
        """, key.Subject, key.Generation, key.Destination.ToString(), key.Thread.ToString(), key.Kind,
            _clock.GetUtcNow().ToUnixTimeMilliseconds(), includeExpired));

    internal bool WasDelivered(DeliveryKey key) => LastDelivered(key).HasValue;

    internal void Confirm(DeliveryKey key, DateTimeOffset sentAt, DateTimeOffset? expires = null) =>
        Run(s => Confirm(s, key, sentAt, expires));

    internal static int Confirm(Session s, DeliveryKey key, DateTimeOffset sentAt, DateTimeOffset? expires) =>
        s.Execute("""
            INSERT INTO receipts(subject,generation,destination,thread,kind,sent,expires)
            SELECT subject,generation,@p2,@p3,@p4,@p5,@p6 FROM observations WHERE subject=@p0 AND generation=@p1
            ON CONFLICT DO UPDATE SET sent=excluded.sent, expires=excluded.expires WHERE excluded.sent > receipts.sent
            """, key.Subject, key.Generation, key.Destination.ToString(), key.Thread.ToString(), key.Kind,
            sentAt.ToUnixTimeMilliseconds(), expires?.ToUnixTimeMilliseconds());

    internal void Prune(DateTimeOffset now) =>
        Run(s => s.Execute("DELETE FROM receipts WHERE expires<=@p0", now.ToUnixTimeMilliseconds()));

    public void Dispose()
    {
        lock (_gate)
        {
            _available = false;
            _connection.Dispose();
        }
    }
}
