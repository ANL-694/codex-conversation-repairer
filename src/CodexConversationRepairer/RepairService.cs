using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace CodexConversationRepairer;

public sealed class RepairService
{
    private readonly AppPaths _paths;

    public RepairService(AppPaths paths)
    {
        _paths = paths;
    }

    public Task<RepairResult> RepairAsync(
        ThreadRecord thread,
        string requestedCwd,
        RepairOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new RepairOptions();
        return Task.Run(() => Repair(thread, requestedCwd, options, cancellationToken), cancellationToken);
    }

    private RepairResult Repair(
        ThreadRecord thread,
        string requestedCwd,
        RepairOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var newCwd = PathUtilities.NormalizeDisplayPath(requestedCwd);
        if (!PathUtilities.IsAbsoluteWindowsPath(newCwd))
        {
            throw new ArgumentException("请选择有效的绝对项目目录。", nameof(requestedCwd));
        }

        if (!Directory.Exists(newCwd))
        {
            throw new DirectoryNotFoundException($"目标目录不存在：{newCwd}");
        }

        if (options.RequireCodexStopped)
        {
            var processes = CodexProcessDetector.FindRunningProcesses();
            if (processes.Count > 0)
            {
                throw new InvalidOperationException("Codex 仍在运行。请从系统托盘完全退出 Codex 后再修复。\n\n" +
                    string.Join("\n", processes.Select(process => $"{process.Name} (PID {process.Id})")));
            }
        }

        var rolloutPath = PathUtilities.NormalizeDisplayPath(thread.RolloutPath);
        if (!File.Exists(rolloutPath))
        {
            throw new FileNotFoundException("所选对话的会话 JSONL 不存在。", rolloutPath);
        }

        Directory.CreateDirectory(_paths.BackupsDirectory);
        var backupDirectory = Path.Combine(
            _paths.BackupsDirectory,
            $"conversation-repair-{DateTime.Now:yyyyMMdd-HHmmss}-{thread.Id}");
        Directory.CreateDirectory(backupDirectory);

        var oldCwd = ReadCurrentCwd(thread.Id);
        BackupStateFiles(backupDirectory, rolloutPath);
        var stagedSessionPath = SessionMetadataFile.StageCwdUpdate(rolloutPath, thread.Id, newCwd);
        var databaseUpdated = false;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            UpdateDatabaseCwd(thread.Id, newCwd);
            databaseUpdated = true;
            File.Move(stagedSessionPath, rolloutPath, true);

            var databaseCwd = ReadCurrentCwd(thread.Id);
            var sessionCwd = SessionMetadataFile.TryReadCwd(rolloutPath);
            if (!PathUtilities.PathsEqual(databaseCwd, newCwd) || !PathUtilities.PathsEqual(sessionCwd, newCwd))
            {
                throw new InvalidDataException("修复后的数据库与会话 JSONL 校验不一致。");
            }

            var integrityResult = RunIntegrityCheck();
            if (!string.Equals(integrityResult, "ok", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"数据库完整性校验失败：{integrityResult}");
            }

            WriteManifest(backupDirectory, thread, oldCwd, newCwd, integrityResult, "success", null);
            return new RepairResult
            {
                ThreadId = thread.Id,
                OldCwd = oldCwd,
                NewCwd = newCwd,
                BackupDirectory = backupDirectory,
                IntegrityResult = integrityResult
            };
        }
        catch (Exception error)
        {
            TryDelete(stagedSessionPath);
            if (databaseUpdated)
            {
                try
                {
                    UpdateDatabaseCwd(thread.Id, oldCwd);
                }
                catch
                {
                }
            }

            TryRestoreSessionFile(backupDirectory, rolloutPath);
            WriteManifest(backupDirectory, thread, oldCwd, newCwd, "not-completed", "failed", error.Message);
            throw;
        }
    }

    private string ReadCurrentCwd(string threadId)
    {
        using var connection = OpenDatabase(SqliteOpenMode.ReadWrite);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT cwd FROM threads WHERE id = $id";
        command.Parameters.AddWithValue("$id", threadId);
        return command.ExecuteScalar() as string
            ?? throw new InvalidOperationException("状态数据库中未找到所选对话。");
    }

    private void UpdateDatabaseCwd(string threadId, string newCwd)
    {
        using var connection = OpenDatabase(SqliteOpenMode.ReadWrite);
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE threads SET cwd = $cwd WHERE id = $id";
        command.Parameters.AddWithValue("$cwd", newCwd);
        command.Parameters.AddWithValue("$id", threadId);
        if (command.ExecuteNonQuery() != 1)
        {
            throw new InvalidOperationException("数据库修复未命中唯一对话记录。");
        }

        transaction.Commit();
    }

    private string RunIntegrityCheck()
    {
        using var connection = OpenDatabase(SqliteOpenMode.ReadOnly);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check";
        return command.ExecuteScalar()?.ToString() ?? "unknown";
    }

    private SqliteConnection OpenDatabase(SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _paths.StateDatabasePath,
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

    private void BackupStateFiles(string backupDirectory, string rolloutPath)
    {
        CopyIfExists(_paths.StateDatabasePath, Path.Combine(backupDirectory, "state_5.sqlite"));
        CopyIfExists(_paths.StateDatabasePath + "-wal", Path.Combine(backupDirectory, "state_5.sqlite-wal"));
        CopyIfExists(_paths.StateDatabasePath + "-shm", Path.Combine(backupDirectory, "state_5.sqlite-shm"));
        CopyIfExists(_paths.GlobalStatePath, Path.Combine(backupDirectory, ".codex-global-state.json"));
        File.Copy(rolloutPath, Path.Combine(backupDirectory, Path.GetFileName(rolloutPath)), true);
    }

    private static void CopyIfExists(string source, string destination)
    {
        if (File.Exists(source))
        {
            File.Copy(source, destination, true);
        }
    }

    private static void TryRestoreSessionFile(string backupDirectory, string rolloutPath)
    {
        try
        {
            var backup = Path.Combine(backupDirectory, Path.GetFileName(rolloutPath));
            if (File.Exists(backup))
            {
                File.Copy(backup, rolloutPath, true);
            }
        }
        catch
        {
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private void WriteManifest(
        string backupDirectory,
        ThreadRecord thread,
        string oldCwd,
        string newCwd,
        string integrityResult,
        string status,
        string? error)
    {
        var manifest = new
        {
            tool = "Codex 对话修复器",
            toolVersion = AppInfo.Version,
            status,
            threadId = thread.Id,
            title = thread.Title,
            oldCwd,
            newCwd,
            databasePath = _paths.StateDatabasePath,
            sessionPath = thread.RolloutPath,
            integrityResult,
            error,
            createdAt = DateTimeOffset.Now
        };
        var json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        File.WriteAllText(Path.Combine(backupDirectory, "repair.json"), json, new UTF8Encoding(false));
    }
}
