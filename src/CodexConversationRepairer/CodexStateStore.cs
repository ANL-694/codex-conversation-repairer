using Microsoft.Data.Sqlite;

namespace CodexConversationRepairer;

public sealed class CodexStateStore
{
    private readonly AppPaths _paths;

    public CodexStateStore(AppPaths paths)
    {
        _paths = paths;
    }

    public ThreadSnapshot ReadThread(string threadId)
    {
        using var connection = OpenDatabase(_paths.StateDatabasePath, SqliteOpenMode.ReadOnly);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, title, cwd, rollout_path, archived
            FROM threads
            WHERE id = $id
            """;
        command.Parameters.AddWithValue("$id", threadId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            throw new InvalidOperationException("状态数据库中未找到所选对话。");
        }

        return new ThreadSnapshot
        {
            Id = reader.GetString(0),
            Title = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
            Cwd = reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
            RolloutPath = reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
            Archived = !reader.IsDBNull(4) && reader.GetInt64(4) != 0
        };
    }

    public void UpdateThreadCwd(string threadId, string cwd)
    {
        using var connection = OpenDatabase(_paths.StateDatabasePath, SqliteOpenMode.ReadWrite);
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE threads SET cwd = $cwd WHERE id = $id";
        command.Parameters.AddWithValue("$cwd", cwd);
        command.Parameters.AddWithValue("$id", threadId);
        if (command.ExecuteNonQuery() != 1)
        {
            throw new InvalidOperationException("数据库修复未命中唯一对话记录。");
        }

        transaction.Commit();
    }

    public void CreateConsistentBackup(string destinationPath)
    {
        using var source = OpenDatabase(_paths.StateDatabasePath, SqliteOpenMode.ReadOnly);
        using var destination = OpenDatabase(destinationPath, SqliteOpenMode.ReadWriteCreate);
        source.BackupDatabase(destination);
    }

    public string RunIntegrityCheck(string? databasePath = null)
    {
        using var connection = OpenDatabase(databasePath ?? _paths.StateDatabasePath, SqliteOpenMode.ReadOnly);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check";
        return command.ExecuteScalar()?.ToString() ?? "unknown";
    }

    public async Task<bool> WaitForArchivedStateAsync(
        string threadId,
        bool expectedArchived,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ReadThread(threadId).Archived == expectedArchived)
            {
                return true;
            }

            await Task.Delay(150, cancellationToken);
        }
        while (DateTime.UtcNow < deadline);

        return ReadThread(threadId).Archived == expectedArchived;
    }

    private static SqliteConnection OpenDatabase(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Pooling = false,
            Cache = SqliteCacheMode.Private
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA busy_timeout = 5000";
        command.ExecuteNonQuery();
        return connection;
    }
}
