using KAROS.Core.Models;
using KAROS.Core.Settings;
using Microsoft.Data.Sqlite;

namespace KAROS.Core.Tasks;

/// <summary>
/// Local SQLite repository for active To-do items and completed-task history logs.
/// </summary>
public sealed class TaskRepository : IDisposable
{
    private readonly string _connectionString;
    private readonly Lock _sync = new();

    public TaskRepository(AppPaths paths)
    {
        paths.EnsureDirectoriesExist();
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = paths.DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        InitializeSchema();
    }

    private void InitializeSchema()
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;

                CREATE TABLE IF NOT EXISTS tasks (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    text TEXT NOT NULL,
                    created_at_utc TEXT NOT NULL,
                    updated_at_utc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS task_logs (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    original_task_id INTEGER NOT NULL,
                    text TEXT NOT NULL,
                    created_at_utc TEXT NOT NULL,
                    completed_at_utc TEXT NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<TodoTask> GetActiveTasks()
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, text, created_at_utc, updated_at_utc FROM tasks ORDER BY id ASC;";

            var list = new List<TodoTask>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new TodoTask
                {
                    Id = reader.GetInt64(0),
                    Text = reader.GetString(1),
                    CreatedAtUtc = DateTimeOffset.Parse(reader.GetString(2)),
                    UpdatedAtUtc = DateTimeOffset.Parse(reader.GetString(3))
                });
            }
            return list;
        }
    }

    public TodoTask AddTask(string text)
    {
        var trimmed = (text ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            throw new ArgumentException("Task text cannot be empty.", nameof(text));
        }

        var now = DateTimeOffset.UtcNow;
        var nowStr = now.ToString("O");

        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO tasks (text, created_at_utc, updated_at_utc)
                VALUES ($text, $created, $updated);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$text", trimmed);
            cmd.Parameters.AddWithValue("$created", nowStr);
            cmd.Parameters.AddWithValue("$updated", nowStr);

            var id = Convert.ToInt64(cmd.ExecuteScalar());
            return new TodoTask
            {
                Id = id,
                Text = trimmed,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
        }
    }

    public bool UpdateTask(long id, string newText)
    {
        var trimmed = (newText ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE tasks
                SET text = $text, updated_at_utc = $updated
                WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$text", trimmed);
            cmd.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O"));
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public bool DeleteTask(long id)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM tasks WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    /// <summary>
    /// Marks an active task completed: atomically moves it from active tasks to completed history with timestamp.
    /// </summary>
    public CompletedTaskLog? CompleteTask(long id)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            TodoTask? existing = null;
            using (var selectCmd = conn.CreateCommand())
            {
                selectCmd.Transaction = tx;
                selectCmd.CommandText = "SELECT id, text, created_at_utc, updated_at_utc FROM tasks WHERE id = $id;";
                selectCmd.Parameters.AddWithValue("$id", id);
                using var reader = selectCmd.ExecuteReader();
                if (reader.Read())
                {
                    existing = new TodoTask
                    {
                        Id = reader.GetInt64(0),
                        Text = reader.GetString(1),
                        CreatedAtUtc = DateTimeOffset.Parse(reader.GetString(2)),
                        UpdatedAtUtc = DateTimeOffset.Parse(reader.GetString(3))
                    };
                }
            }

            if (existing is null)
            {
                tx.Rollback();
                return null;
            }

            var completedUtc = DateTimeOffset.UtcNow;
            long logId;
            using (var insertLog = conn.CreateCommand())
            {
                insertLog.Transaction = tx;
                insertLog.CommandText = """
                    INSERT INTO task_logs (original_task_id, text, created_at_utc, completed_at_utc)
                    VALUES ($origId, $text, $created, $completed);
                    SELECT last_insert_rowid();
                    """;
                insertLog.Parameters.AddWithValue("$origId", existing.Id);
                insertLog.Parameters.AddWithValue("$text", existing.Text);
                insertLog.Parameters.AddWithValue("$created", existing.CreatedAtUtc.ToString("O"));
                insertLog.Parameters.AddWithValue("$completed", completedUtc.ToString("O"));
                logId = Convert.ToInt64(insertLog.ExecuteScalar());
            }

            using (var deleteCmd = conn.CreateCommand())
            {
                deleteCmd.Transaction = tx;
                deleteCmd.CommandText = "DELETE FROM tasks WHERE id = $id;";
                deleteCmd.Parameters.AddWithValue("$id", existing.Id);
                deleteCmd.ExecuteNonQuery();
            }

            tx.Commit();

            return new CompletedTaskLog
            {
                Id = logId,
                OriginalTaskId = existing.Id,
                Text = existing.Text,
                CreatedAtUtc = existing.CreatedAtUtc,
                CompletedAtUtc = completedUtc
            };
        }
    }

    public IReadOnlyList<CompletedTaskLog> GetCompletedLogs(int limit = 100)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, original_task_id, text, created_at_utc, completed_at_utc
                FROM task_logs
                ORDER BY completed_at_utc DESC, id DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 1000));

            var logs = new List<CompletedTaskLog>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                logs.Add(new CompletedTaskLog
                {
                    Id = reader.GetInt64(0),
                    OriginalTaskId = reader.GetInt64(1),
                    Text = reader.GetString(2),
                    CreatedAtUtc = DateTimeOffset.Parse(reader.GetString(3)),
                    CompletedAtUtc = DateTimeOffset.Parse(reader.GetString(4))
                });
            }
            return logs;
        }
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            using var conn = new SqliteConnection(_connectionString);
            SqliteConnection.ClearPool(conn);
        }
    }
}
