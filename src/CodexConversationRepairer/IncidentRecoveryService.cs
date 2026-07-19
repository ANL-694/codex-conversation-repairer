using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace CodexConversationRepairer;

public sealed class IncidentRecoveryService
{
    private readonly AppPaths _paths;

    public IncidentRecoveryService(AppPaths paths)
    {
        _paths = paths;
    }

    public IncidentRecoveryPlan Analyze(string backupDirectory, string rootThreadId)
    {
        var safeBackupDirectory = ValidateBackupDirectory(backupDirectory);
        ValidateBackupManifest(safeBackupDirectory, rootThreadId);
        var backupDatabasePath = Path.Combine(safeBackupDirectory, "state_5.sqlite");
        if (!File.Exists(backupDatabasePath))
        {
            throw new FileNotFoundException("事故前备份中缺少 state_5.sqlite。", backupDatabasePath);
        }

        using var backup = OpenDatabase(backupDatabasePath, SqliteOpenMode.ReadOnly);
        using var current = OpenDatabase(_paths.StateDatabasePath, SqliteOpenMode.ReadOnly);
        var backupRoot = ReadThread(backup, rootThreadId)
            ?? throw new InvalidOperationException("事故前备份中没有找到根任务。" );
        var currentRoot = ReadThread(current, rootThreadId)
            ?? throw new InvalidOperationException("当前数据库中没有找到根任务。" );
        if (backupRoot.Archived != currentRoot.Archived ||
            !PathUtilities.PathsEqual(backupRoot.RolloutPath, currentRoot.RolloutPath))
        {
            throw new InvalidOperationException("根任务本身的归档状态已发生额外变化，已拒绝自动恢复。" );
        }

        var descendants = ReadDescendantIds(backup, rootThreadId);
        var candidates = new List<IncidentRecoveryCandidate>();
        var conflicts = new List<string>();
        foreach (var threadId in descendants)
        {
            var before = ReadThread(backup, threadId);
            var now = ReadThread(current, threadId);
            if (before is null || now is null)
            {
                conflicts.Add($"{threadId}：数据库记录缺失");
                continue;
            }

            if (before.Archived == now.Archived &&
                PathUtilities.PathsEqual(before.RolloutPath, now.RolloutPath))
            {
                continue;
            }

            if (before.Archived || !now.Archived)
            {
                conflicts.Add($"{threadId}：归档状态不符合本次事故特征");
                continue;
            }

            var archivedPath = PathUtilities.NormalizeDisplayPath(now.RolloutPath);
            var sessionPath = PathUtilities.NormalizeDisplayPath(before.RolloutPath);
            try
            {
                EnsurePathWithin(archivedPath, _paths.ArchivedSessionsDirectory, "归档源文件");
                EnsurePathWithin(sessionPath, _paths.SessionsDirectory, "恢复目标文件");
            }
            catch (Exception error)
            {
                conflicts.Add($"{threadId}：{error.Message}");
                continue;
            }

            if (!string.Equals(
                    Path.GetFileName(archivedPath),
                    Path.GetFileName(sessionPath),
                    StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(sessionPath).Contains(threadId, StringComparison.OrdinalIgnoreCase))
            {
                conflicts.Add($"{threadId}：会话文件名与任务 ID 不匹配");
                continue;
            }

            if (!File.Exists(archivedPath))
            {
                conflicts.Add($"{threadId}：归档源文件不存在");
                continue;
            }

            if (File.Exists(sessionPath))
            {
                conflicts.Add($"{threadId}：恢复目标位置已有同名文件");
                continue;
            }

            candidates.Add(new IncidentRecoveryCandidate(threadId, archivedPath, sessionPath));
        }

        if (conflicts.Count > 0)
        {
            throw new InvalidOperationException(
                "检测到不属于本次事故的额外差异，已拒绝自动恢复：\n" +
                string.Join("\n", conflicts.Take(10)) +
                (conflicts.Count > 10 ? $"\n其余 {conflicts.Count - 10} 项已省略。" : string.Empty));
        }

        return new IncidentRecoveryPlan(
            rootThreadId,
            safeBackupDirectory,
            descendants.Count,
            candidates);
    }

    public IncidentRecoveryResult Restore(
        string backupDirectory,
        string rootThreadId,
        IncidentRecoverySettings? settings = null)
    {
        settings ??= new IncidentRecoverySettings();
        if (settings.RequireCodexStopped)
        {
            var processes = CodexProcessDetector.FindRunningProcesses();
            if (processes.Count > 0)
            {
                throw new InvalidOperationException(
                    "ChatGPT/Codex 仍在运行，恢复器没有写入任何数据。\n" +
                    string.Join("\n", processes.Select(process => $"{process.Name} (PID {process.Id})")));
            }
        }

        var plan = Analyze(backupDirectory, rootThreadId);
        if (plan.Candidates.Count == 0)
        {
            return new IncidentRecoveryResult(rootThreadId, 0, string.Empty, "ok", true);
        }

        var recoveryBackupDirectory = CreateRecoveryBackup(rootThreadId);
        WriteManifest(recoveryBackupDirectory, plan, "prepared", "not-run", null);
        var moved = new List<IncidentRecoveryCandidate>();
        var committed = false;
        string integrityResult;

        using var connection = OpenDatabase(_paths.StateDatabasePath, SqliteOpenMode.ReadWrite);
        using var transaction = connection.BeginTransaction();
        try
        {
            foreach (var candidate in plan.Candidates)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(candidate.SessionPath)!);
                File.Move(candidate.ArchivedPath, candidate.SessionPath, false);
                moved.Add(candidate);

                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE threads
                    SET rollout_path = $session_path,
                        archived = 0,
                        archived_at = NULL
                    WHERE id = $id
                      AND archived = 1
                      AND rollout_path = $archived_path
                    """;
                update.Parameters.AddWithValue("$session_path", candidate.SessionPath);
                update.Parameters.AddWithValue("$id", candidate.ThreadId);
                update.Parameters.AddWithValue("$archived_path", candidate.ArchivedPath);
                if (update.ExecuteNonQuery() != 1)
                {
                    throw new InvalidOperationException($"数据库记录未按预期命中：{candidate.ThreadId}");
                }
            }

            foreach (var candidate in plan.Candidates)
            {
                using var verify = connection.CreateCommand();
                verify.Transaction = transaction;
                verify.CommandText = "SELECT rollout_path, archived, archived_at FROM threads WHERE id = $id";
                verify.Parameters.AddWithValue("$id", candidate.ThreadId);
                using var reader = verify.ExecuteReader();
                if (!reader.Read() ||
                    !PathUtilities.PathsEqual(reader.GetString(0), candidate.SessionPath) ||
                    reader.GetInt64(1) != 0 ||
                    !reader.IsDBNull(2))
                {
                    throw new InvalidDataException($"事务内状态校验失败：{candidate.ThreadId}");
                }
            }

            using (var integrity = connection.CreateCommand())
            {
                integrity.Transaction = transaction;
                integrity.CommandText = "PRAGMA integrity_check";
                integrityResult = integrity.ExecuteScalar()?.ToString() ?? "unknown";
            }

            if (!string.Equals(integrityResult, "ok", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"数据库完整性校验失败：{integrityResult}");
            }

            transaction.Commit();
            committed = true;
        }
        catch (Exception error)
        {
            if (!committed)
            {
                try
                {
                    transaction.Rollback();
                }
                catch
                {
                }

                RollBackFileMoves(moved);
            }

            WriteManifest(
                recoveryBackupDirectory,
                plan,
                committed ? "committed-with-verification-error" : "failed-and-rolled-back",
                "not-completed",
                error.ToString());
            throw;
        }

        VerifyRestoredState(plan);
        WriteManifest(recoveryBackupDirectory, plan, "success", integrityResult, null);
        return new IncidentRecoveryResult(
            rootThreadId,
            plan.Candidates.Count,
            recoveryBackupDirectory,
            integrityResult,
            false);
    }

    private string ValidateBackupDirectory(string backupDirectory)
    {
        var fullPath = Path.GetFullPath(PathUtilities.NormalizeDisplayPath(backupDirectory));
        EnsurePathWithin(fullPath, _paths.BackupsDirectory, "事故前备份目录");
        if (!Directory.Exists(fullPath))
        {
            throw new DirectoryNotFoundException($"事故前备份目录不存在：{fullPath}");
        }

        return fullPath;
    }

    private static void ValidateBackupManifest(string backupDirectory, string rootThreadId)
    {
        var manifestPath = Path.Combine(backupDirectory, "backup.json");
        if (!File.Exists(manifestPath))
        {
            throw new FileNotFoundException("事故前备份缺少 backup.json。", manifestPath);
        }

        using var document = JsonDocument.Parse(File.ReadAllText(manifestPath, Encoding.UTF8));
        var root = document.RootElement;
        var manifestThreadId = root.TryGetProperty("threadId", out var threadId)
            ? threadId.GetString()
            : null;
        var status = root.TryGetProperty("status", out var statusValue)
            ? statusValue.GetString()
            : null;
        var integrity = root.TryGetProperty("integrityResult", out var integrityValue)
            ? integrityValue.GetString()
            : null;
        if (!string.Equals(manifestThreadId, rootThreadId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(status, "complete", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("事故前备份清单与根任务不匹配或备份不完整。" );
        }
    }

    private string CreateRecoveryBackup(string rootThreadId)
    {
        Directory.CreateDirectory(_paths.BackupsDirectory);
        var directory = Path.Combine(
            _paths.BackupsDirectory,
            $"conversation-incident-recovery-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{rootThreadId}");
        Directory.CreateDirectory(directory);
        new CodexStateStore(_paths).CreateConsistentBackup(
            Path.Combine(directory, "state_5.before-recovery.sqlite"));
        CopyIfExists(_paths.StateDatabasePath + "-wal", Path.Combine(directory, "state_5.sqlite-wal"));
        CopyIfExists(_paths.StateDatabasePath + "-shm", Path.Combine(directory, "state_5.sqlite-shm"));
        CopyIfExists(_paths.GlobalStatePath, Path.Combine(directory, ".codex-global-state.json"));
        return directory;
    }

    private static void CopyIfExists(string source, string destination)
    {
        if (File.Exists(source))
        {
            File.Copy(source, destination, true);
        }
    }

    private void VerifyRestoredState(IncidentRecoveryPlan plan)
    {
        using var connection = OpenDatabase(_paths.StateDatabasePath, SqliteOpenMode.ReadOnly);
        foreach (var candidate in plan.Candidates)
        {
            var row = ReadThread(connection, candidate.ThreadId)
                ?? throw new InvalidDataException($"恢复后记录缺失：{candidate.ThreadId}");
            if (row.Archived || !PathUtilities.PathsEqual(row.RolloutPath, candidate.SessionPath))
            {
                throw new InvalidDataException($"恢复后数据库状态不一致：{candidate.ThreadId}");
            }

            if (!File.Exists(candidate.SessionPath) || File.Exists(candidate.ArchivedPath))
            {
                throw new InvalidDataException($"恢复后会话文件位置不一致：{candidate.ThreadId}");
            }
        }
    }

    private static void RollBackFileMoves(IReadOnlyList<IncidentRecoveryCandidate> moved)
    {
        for (var index = moved.Count - 1; index >= 0; index--)
        {
            var candidate = moved[index];
            try
            {
                if (File.Exists(candidate.SessionPath) && !File.Exists(candidate.ArchivedPath))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(candidate.ArchivedPath)!);
                    File.Move(candidate.SessionPath, candidate.ArchivedPath, false);
                }
            }
            catch
            {
            }
        }
    }

    private static List<string> ReadDescendantIds(SqliteConnection connection, string rootThreadId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            WITH RECURSIVE descendants(id) AS (
                SELECT child_thread_id
                FROM thread_spawn_edges
                WHERE parent_thread_id = $root_id
                UNION
                SELECT edge.child_thread_id
                FROM thread_spawn_edges edge
                INNER JOIN descendants ON edge.parent_thread_id = descendants.id
            )
            SELECT id FROM descendants
            """;
        command.Parameters.AddWithValue("$root_id", rootThreadId);
        var result = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(reader.GetString(0));
        }

        return result;
    }

    private static RecoveryThreadRow? ReadThread(SqliteConnection connection, string threadId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, rollout_path, archived FROM threads WHERE id = $id";
        command.Parameters.AddWithValue("$id", threadId);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new RecoveryThreadRow(reader.GetString(0), reader.GetString(1), reader.GetInt64(2) != 0)
            : null;
    }

    private static void EnsurePathWithin(string path, string root, string label)
    {
        var fullPath = Path.GetFullPath(PathUtilities.NormalizeDisplayPath(path));
        var fullRoot = Path.GetFullPath(PathUtilities.NormalizeDisplayPath(root))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!fullPath.StartsWith(
                fullRoot + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"{label}超出允许目录：{fullPath}");
        }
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

    private static void WriteManifest(
        string recoveryBackupDirectory,
        IncidentRecoveryPlan plan,
        string status,
        string integrityResult,
        string? error)
    {
        var manifest = new
        {
            tool = "Codex 对话修复器",
            toolVersion = AppInfo.Version,
            operation = "IncidentArchiveRecovery",
            status,
            rootThreadId = plan.RootThreadId,
            sourceBackupDirectory = plan.BackupDirectory,
            descendantCount = plan.DescendantCount,
            restoreCount = plan.Candidates.Count,
            candidates = plan.Candidates.Select(candidate => new
            {
                threadId = candidate.ThreadId,
                archivedPath = candidate.ArchivedPath,
                sessionPath = candidate.SessionPath
            }),
            integrityResult,
            error,
            updatedAt = DateTimeOffset.Now
        };
        var json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        File.WriteAllText(
            Path.Combine(recoveryBackupDirectory, "incident-recovery.json"),
            json,
            new UTF8Encoding(false));
    }

    private sealed record RecoveryThreadRow(string Id, string RolloutPath, bool Archived);
}
