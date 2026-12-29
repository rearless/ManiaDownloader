using Microsoft.Data.Sqlite;

namespace Mania;

// Queue order is append-only. Updating a task in place must keep its original position.
// A submission is keyed by its staging file, since one job can be sent more than once.
internal sealed class QueueStore(Store store)
{
    readonly Rows<Job> tasks = new("queue_jobs", j => j.Id, j => j.Revision);
    readonly Rows<Submission> sent = new("queue_sent", s => s.File, _ => 0);

    static bool HasTables(SqliteConnection db)
    {
        using var query = db.CreateCommand();
        query.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='queue_jobs'";
        return query.ExecuteScalar() != null;
    }

    // Read-only diagnostics must work on both sides of the migration without upgrading a profile.
    internal static List<Job> ReadJobs(Store store)
    {
        using var db = store.Open();
        return HasTables(db) ? new QueueStore(store).tasks.Read(db) : store.Read("jobs", new List<Job>());
    }

    internal (List<Job>, List<Submission>) Load()
    {
        using var db = store.Open();
        if (HasTables(db)) return (tasks.Read(db), sent.Read(db));

        // Creating the tables, converting both legacy JSON arrays and retiring the
        // old keys are one transaction. An interrupted migration can be retried.
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT v FROM data WHERE k=$key";
        var key = cmd.Parameters.Add("$key", SqliteType.Text);
        List<T> Legacy<T>(string name)
        {
            key.Value = name;
            return cmd.ExecuteScalar() is string json
                ? JsonSerializer.Deserialize<List<T>>(json) ?? throw new InvalidDataException("旧队列数据无效")
                : [];
        }
        var jobs = Legacy<Job>("jobs");
        var submissions = Legacy<Submission>("sent");
        tasks.Create(tx, jobs);
        sent.Create(tx, submissions);
        cmd.CommandText = "DELETE FROM data WHERE k IN ('jobs','sent')";
        cmd.ExecuteNonQuery();
        tx.Commit();
        return (jobs, submissions);
    }

    public void Save(List<Job> jobs, List<Submission> submissions)
    {
        var a = tasks.Diff(jobs);
        var b = sent.Diff(submissions);
        if (a.Empty && b.Empty) return;

        using var db = store.Open();
        using var tx = db.BeginTransaction();
        tasks.Write(tx, a);
        sent.Write(tx, b);
        tx.Commit();
        // Don't mark a failed change as saved. The next save must retry it.
        tasks.Accept(a);
        sent.Accept(b);
    }

    sealed class Rows<T>(string table, Func<T, string> id, Func<T, int> revision) where T : class
    {
        readonly Dictionary<string, (T Item, int Revision)> saved = [];

        public List<T> Read(SqliteConnection db)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = $"SELECT id, payload FROM {table} ORDER BY position";
            using var reader = cmd.ExecuteReader();
            var result = new List<T>();
            while (reader.Read())
            {
                var item = JsonSerializer.Deserialize<T>(reader.GetString(1));
                if (item == null || id(item) != reader.GetString(0))
                    throw new InvalidDataException("队列记录与索引不匹配");
                saved.Add(id(item), (item, revision(item)));
                result.Add(item);
            }
            return result;
        }

        public void Create(SqliteTransaction tx, List<T> items)
        {
            using var cmd = tx.Connection!.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"""
                CREATE TABLE {table} (
                    position INTEGER PRIMARY KEY, id TEXT NOT NULL UNIQUE, payload TEXT NOT NULL
                )
                """;
            cmd.ExecuteNonQuery();
            foreach (var item in items) saved.Add(id(item), (item, revision(item)));
            Write(tx, new(items, []));
        }

        public readonly record struct Changes(List<T> Updated, List<string> Removed)
        {
            public bool Empty => Updated.Count == 0 && Removed.Count == 0;
        }

        public Changes Diff(List<T> items)
        {
            int added = 0;
            List<T> updated = [];
            foreach (var item in items)
            {
                if (!saved.TryGetValue(id(item), out var old)) added++;
                else if (ReferenceEquals(old.Item, item) && old.Revision == revision(item)) continue;
                updated.Add(item);
            }
            if (saved.Count + added == items.Count) return new(updated, []);
            var remaining = items.Select(id).ToHashSet();
            return new(updated, saved.Keys.Where(k => !remaining.Contains(k)).ToList());
        }

        public void Write(SqliteTransaction tx, Changes changes)
        {
            if (changes.Empty) return;
            using var cmd = tx.Connection!.CreateCommand();
            cmd.Transaction = tx;
            var key = cmd.Parameters.Add("$id", SqliteType.Text);
            cmd.CommandText = $"DELETE FROM {table} WHERE id=$id";
            foreach (var removed in changes.Removed)
            {
                key.Value = removed;
                cmd.ExecuteNonQuery();
            }
            if (changes.Updated.Count == 0) return;
            cmd.CommandText = $"""
                INSERT INTO {table}(id,payload) VALUES($id,$payload)
                ON CONFLICT(id) DO UPDATE SET payload=excluded.payload WHERE payload<>excluded.payload
                """;
            var data = cmd.Parameters.Add("$payload", SqliteType.Text);
            cmd.Prepare();
            foreach (var item in changes.Updated)
            {
                key.Value = id(item);
                data.Value = JsonSerializer.Serialize(item);
                cmd.ExecuteNonQuery();
            }
        }

        public void Accept(Changes changes)
        {
            foreach (var key in changes.Removed) saved.Remove(key);
            foreach (var item in changes.Updated) saved[id(item)] = (item, revision(item));
        }
    }
}
