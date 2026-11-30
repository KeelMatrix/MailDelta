using System.Text.Json;
using KeelMatrix.MailDelta;
using Microsoft.Data.Sqlite;

namespace TransactionalInbox;

internal enum CommitResult { Applied, AlreadyCommitted, Conflict, Unchanged }

internal sealed class ProjectionStore : IDisposable
{
    private readonly SqliteConnection db;

    internal ProjectionStore(string path)
    {
        db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS mailbox (
              account TEXT, folder TEXT, revision TEXT NOT NULL, checkpoint BLOB NOT NULL,
              PRIMARY KEY(account,folder));
            CREATE TABLE IF NOT EXISTS projection (
              account TEXT, folder TEXT, uid INTEGER, flags INTEGER NOT NULL, keywords TEXT NOT NULL,
              PRIMARY KEY(account,folder,uid));
            """;
        command.ExecuteNonQuery();
    }

    internal MailCheckpoint? Load(MailboxBinding binding)
    {
        using var cmd = Command(binding, null, "SELECT checkpoint FROM mailbox WHERE account=$a AND folder=$f");
        return cmd.ExecuteScalar() is byte[] bytes ? MailCheckpointCodec.Decode(bytes) : null;
    }

    internal List<(long Uid, long Flags, string Keywords)> ReadProjection(MailboxBinding binding)
    {
        using var cmd = Command(binding, null, "SELECT uid,flags,keywords FROM projection WHERE account=$a AND folder=$f ORDER BY uid");
        using var reader = cmd.ExecuteReader();
        var rows = new List<(long, long, string)>();
        while (reader.Read()) rows.Add((reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2)));
        return rows;
    }

    internal CommitResult Commit(MailDeltaBatch batch, Action? beforeCommit = null)
    {
        if (batch.Kind == MailDeltaKind.Unchanged) return CommitResult.Unchanged;
        var next = batch.NextCheckpoint;
        var binding = next.Binding;
        using var tx = db.BeginTransaction();
        using var cas = Command(binding, tx, batch.Kind == MailDeltaKind.Initial
            ? "INSERT INTO mailbox VALUES ($a,$f,$next,$bytes) ON CONFLICT(account,folder) DO NOTHING"
            : "UPDATE mailbox SET revision=$next, checkpoint=$bytes WHERE account=$a AND folder=$f AND revision=$base");
        cas.Parameters.AddWithValue("$next", next.Revision.ToString("D"));
        cas.Parameters.AddWithValue("$bytes", MailCheckpointCodec.Encode(next));
        if (batch.BaseRevision.HasValue) cas.Parameters.AddWithValue("$base", batch.BaseRevision.Value.ToString("D"));
        if (cas.ExecuteNonQuery() == 0)
        {
            using var read = Command(binding, tx, "SELECT revision FROM mailbox WHERE account=$a AND folder=$f");
            bool duplicate = read.ExecuteScalar() as string == next.Revision.ToString("D");
            tx.Rollback();
            return duplicate ? CommitResult.AlreadyCommitted : CommitResult.Conflict;
        }

        if (batch.Kind == MailDeltaKind.Reset)
        {
            using var clear = Command(binding, tx, "DELETE FROM projection WHERE account=$a AND folder=$f");
            clear.ExecuteNonQuery();
        }
        foreach (uint uid in batch.Removed)
        {
            using var delete = Command(binding, tx, "DELETE FROM projection WHERE account=$a AND folder=$f AND uid=$uid");
            delete.Parameters.AddWithValue("$uid", (long)uid);
            delete.ExecuteNonQuery();
        }
        foreach (var msg in batch.Current.Concat(batch.Added).Concat(batch.FlagsChanged.Select(c => c.After)))
        {
            using var save = Command(binding, tx, """
                INSERT INTO projection VALUES($a,$f,$uid,$flags,$keywords)
                ON CONFLICT(account,folder,uid) DO UPDATE SET flags=excluded.flags, keywords=excluded.keywords
                """);
            save.Parameters.AddWithValue("$uid", (long)msg.Uid);
            save.Parameters.AddWithValue("$flags", (int)msg.Flags);
            save.Parameters.AddWithValue("$keywords", JsonSerializer.Serialize(msg.Keywords));
            save.ExecuteNonQuery();
        }
        beforeCommit?.Invoke();
        tx.Commit();
        return CommitResult.Applied;
    }

    private SqliteCommand Command(MailboxBinding binding, SqliteTransaction? tx, string sql)
    {
        var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$a", binding.AccountKey);
        cmd.Parameters.AddWithValue("$f", binding.FolderName);
        return cmd;
    }

    public void Dispose() => db.Dispose();
}
