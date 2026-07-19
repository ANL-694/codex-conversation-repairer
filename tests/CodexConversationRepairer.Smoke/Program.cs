using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Security.Cryptography;
using CodexConversationRepairer;
using Microsoft.Data.Sqlite;

var root = Path.Combine(Path.GetTempPath(), "codex-conversation-repairer-smoke-" + Guid.NewGuid().ToString("N"));
var codexHome = Path.Combine(root, ".codex");
var projectPath = Path.Combine(root, "项目目录");
var sessionsPath = Path.Combine(codexHome, "sessions", "2026", "07", "17");
var archivedSessionsPath = Path.Combine(codexHome, "archived_sessions");
var threadId = "019f6e5f-f4e4-7dd1-9ea7-03ca8ac03893";
var childThreadId = "019f6e60-0000-7000-8000-000000000001";
var projectId = "ceea8cc1-3a47-4f50-9006-cedd0a7ef170";
var rolloutPath = Path.Combine(sessionsPath, $"rollout-test-{threadId}.jsonl");
var childRolloutPath = Path.Combine(sessionsPath, $"rollout-test-{childThreadId}.jsonl");

try
{
    Directory.CreateDirectory(projectPath);
    Directory.CreateDirectory(sessionsPath);
    Directory.CreateDirectory(archivedSessionsPath);
    var paths = new AppPaths(codexHome);

    await using (var connection = new SqliteConnection($"Data Source={paths.StateDatabasePath}"))
    {
        await connection.OpenAsync();
        var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE threads (
                id TEXT PRIMARY KEY,
                title TEXT NOT NULL,
                cwd TEXT NOT NULL,
                rollout_path TEXT NOT NULL,
                archived INTEGER NOT NULL DEFAULT 0,
                archived_at INTEGER,
                cli_version TEXT NOT NULL DEFAULT '',
                updated_at INTEGER NOT NULL,
                updated_at_ms INTEGER,
                thread_source TEXT,
                agent_path TEXT
            );
            CREATE TABLE thread_spawn_edges (
                parent_thread_id TEXT NOT NULL,
                child_thread_id TEXT NOT NULL PRIMARY KEY,
                status TEXT NOT NULL
            );
            INSERT INTO threads (id, title, cwd, rollout_path, archived, cli_version, updated_at, updated_at_ms, thread_source, agent_path)
            VALUES ($id, '飞书通知', $cwd, $rollout, 0, '0.145.0-alpha.18', 1784263213, 1784263213000, 'user', NULL);
            INSERT INTO threads (id, title, cwd, rollout_path, archived, cli_version, updated_at, updated_at_ms, thread_source, agent_path)
            VALUES ($childId, '内部检查子任务', $projectPath, $childRollout, 0, '0.145.0-alpha.18', 1784263212, 1784263212000, 'subagent', '/root/check');
            INSERT INTO thread_spawn_edges (parent_thread_id, child_thread_id, status)
            VALUES ($id, $childId, 'closed');
            """;
        command.Parameters.AddWithValue("$id", threadId);
        command.Parameters.AddWithValue("$childId", childThreadId);
        command.Parameters.AddWithValue("$cwd", projectId);
        command.Parameters.AddWithValue("$rollout", rolloutPath);
        command.Parameters.AddWithValue("$projectPath", projectPath);
        command.Parameters.AddWithValue("$childRollout", childRolloutPath);
        await command.ExecuteNonQueryAsync();
    }

    var globalState = new
    {
        localProjects = new Dictionary<string, object>
        {
            [projectId] = new { id = projectId, name = "对接飞书", rootPaths = new[] { projectPath } }
        },
        assignments = new Dictionary<string, object>
        {
            [threadId] = new { projectKind = "local", projectId, cwd = projectPath, pendingCoreUpdate = false }
        }
    };
    var globalJson = JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["local-projects"] = globalState.localProjects,
        ["thread-project-assignments"] = globalState.assignments
    }, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    await File.WriteAllTextAsync(paths.GlobalStatePath, globalJson, new UTF8Encoding(false));

    var sessionMeta = JsonSerializer.Serialize(new
    {
        timestamp = "2026-07-17T04:40:24.576Z",
        type = "session_meta",
        payload = new
        {
            session_id = threadId,
            id = threadId,
            cwd = projectId,
            originator = "Codex Desktop",
            title = "飞书通知"
        }
    }, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    await File.WriteAllTextAsync(rolloutPath, sessionMeta + "\r\n" + "{\"type\":\"event_msg\",\"payload\":{\"message\":\"中文保持正常\"}}\r\n", new UTF8Encoding(false));
    var childSessionMeta = JsonSerializer.Serialize(new
    {
        timestamp = "2026-07-17T04:40:23.576Z",
        type = "session_meta",
        payload = new
        {
            session_id = childThreadId,
            id = childThreadId,
            cwd = projectPath,
            originator = "Codex Desktop",
            title = "内部检查子任务"
        }
    }, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    await File.WriteAllTextAsync(childRolloutPath, childSessionMeta + "\r\n", new UTF8Encoding(false));
    await File.WriteAllTextAsync(
        Path.Combine(archivedSessionsPath, "rollout-archived-test.jsonl"),
        "{\"type\":\"event_msg\",\"payload\":{\"message\":\"归档对话\"}}\r\n",
        new UTF8Encoding(false));

    var scanner = new CodexStateScanner(paths);
    var records = await scanner.ScanAsync();
    var broken = records.Single(item => item.Id == threadId);
    var child = records.Single(item => item.Id == childThreadId);
    Assert(broken.Health == ThreadHealth.Error, "扫描器没有识别 UUID cwd");
    Assert(PathUtilities.PathsEqual(broken.SuggestedCwd, projectPath), "未给出项目映射建议路径");
    Assert(!broken.IsSpawnChild, "主对话被错误识别为子任务");
    Assert(child.IsSpawnChild, "代理子任务没有被识别");

    var onlineBackupService = new OnlineBackupService(paths, new CodexStateStore(paths));
    var manualBackup = await onlineBackupService.CreateManualAsync(broken);
    Assert(manualBackup.IntegrityResult == "ok", "手动备份数据库完整性校验失败");
    Assert(Path.GetFileName(manualBackup.Directory).StartsWith("conversation-manual-backup-", StringComparison.Ordinal), "手动备份目录前缀不正确");
    var manualManifestPath = Path.Combine(manualBackup.Directory, "backup.json");
    Assert(File.Exists(manualManifestPath), "手动备份未生成 backup.json");
    using (var manualManifest = JsonDocument.Parse(await File.ReadAllTextAsync(manualManifestPath, Encoding.UTF8)))
    {
        Assert(manualManifest.RootElement.GetProperty("backupPurpose").GetString() == "Manual", "手动备份清单用途不正确");
        Assert(manualManifest.RootElement.GetProperty("threadId").GetString() == threadId, "手动备份清单对话 ID 不正确");
        Assert(manualManifest.RootElement.GetProperty("sessionSha256").GetString() == manualBackup.SessionSha256, "手动备份清单哈希不正确");
    }

    var manualSessionPath = Path.Combine(manualBackup.Directory, Path.GetFileName(rolloutPath));
    var expectedHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(manualSessionPath))).ToLowerInvariant();
    Assert(expectedHash == manualBackup.SessionSha256, "手动备份会话 SHA-256 校验失败");
    Assert(manualBackup.SessionBytes == new FileInfo(manualSessionPath).Length, "手动备份会话大小不正确");

    var catalogService = new BackupCatalogService(paths);
    var catalog = await catalogService.ScanAsync();
    Assert(catalog.Storage.SessionsBytes > 0, "未统计原始对话容量");
    Assert(catalog.Storage.ArchivedSessionsBytes > 0, "未统计归档对话容量");
    Assert(catalog.Storage.BackupsBytes > 0, "未统计备份容量");
    Assert(catalog.Backups.Any(item =>
        item.Kind == BackupKind.ManualConversation &&
        PathUtilities.PathsEqual(item.FullPath, manualBackup.Directory)), "备份列表未识别手动对话备份");
    Assert(PathUtilities.PathsEqual(
        catalogService.ValidateBackupItemPath(manualBackup.Directory),
        manualBackup.Directory), "合法备份目录被路径保护错误拒绝");
    AssertThrows<InvalidOperationException>(
        () => catalogService.ValidateBackupItemPath(paths.SessionsDirectory),
        "路径保护没有拒绝原始对话目录");
    AssertThrows<InvalidOperationException>(
        () => catalogService.ValidateBackupItemPath(paths.ArchivedSessionsDirectory),
        "路径保护没有拒绝归档对话目录");
    AssertThrows<InvalidOperationException>(
        () => catalogService.ValidateBackupItemPath(paths.BackupsDirectory),
        "路径保护没有拒绝备份根目录");
    AssertThrows<InvalidOperationException>(
        () => catalogService.ValidateBackupItemPath(manualSessionPath),
        "路径保护没有拒绝备份目录中的嵌套文件");
    Assert(ByteSizeFormatter.Format(1024) == "1.00 KB", "容量格式化结果不正确");

    var repairService = new RepairService(paths);
    if (CodexProcessDetector.FindRunningProcesses().Count > 0)
    {
        var blockedWhileRunning = false;
        try
        {
            await repairService.RepairAsync(broken, projectPath);
        }
        catch (InvalidOperationException error) when (error.Message.Contains("Codex 仍在运行", StringComparison.Ordinal))
        {
            blockedWhileRunning = true;
        }

        Assert(blockedWhileRunning, "Codex 运行时没有阻止真实写入");
    }

    var result = await repairService.RepairAsync(broken, projectPath, new RepairOptions { RequireCodexStopped = false });
    Assert(result.IntegrityResult == "ok", "数据库完整性校验失败");
    Assert(Directory.Exists(result.BackupDirectory), "未创建备份目录");
    Assert(File.Exists(Path.Combine(result.BackupDirectory, "repair.json")), "未生成修复清单");

    await using (var connection = new SqliteConnection($"Data Source={paths.StateDatabasePath};Mode=ReadOnly"))
    {
        await connection.OpenAsync();
        var command = connection.CreateCommand();
        command.CommandText = "SELECT cwd FROM threads WHERE id = $id";
        command.Parameters.AddWithValue("$id", threadId);
        var repairedCwd = (string?)await command.ExecuteScalarAsync();
        Assert(PathUtilities.PathsEqual(repairedCwd, projectPath), "数据库 cwd 未修复");
    }

    Assert(PathUtilities.PathsEqual(SessionMetadataFile.TryReadCwd(rolloutPath), projectPath), "JSONL cwd 未修复");
    var sessionText = await File.ReadAllTextAsync(rolloutPath, Encoding.UTF8);
    Assert(sessionText.Contains("中文保持正常", StringComparison.Ordinal), "UTF-8 中文内容被损坏");
    Assert(!sessionText.Contains('\uFFFD'), "修复后出现替换字符");

    await using (var connection = new SqliteConnection($"Data Source={paths.StateDatabasePath}"))
    {
        await connection.OpenAsync();
        var command = connection.CreateCommand();
        command.CommandText = "UPDATE threads SET cwd = $cwd WHERE id = $id";
        command.Parameters.AddWithValue("$cwd", projectId);
        command.Parameters.AddWithValue("$id", threadId);
        await command.ExecuteNonQueryAsync();
    }

    var stagedSessionPath = SessionMetadataFile.StageCwdUpdate(rolloutPath, threadId, projectId);
    File.Move(stagedSessionPath, rolloutPath, true);
    var brokenAgain = (await scanner.ScanAsync()).Single(item => item.Id == threadId);
    Assert(brokenAgain.Health == ThreadHealth.Error, "热修复前没有重新识别 UUID cwd");

    var fakeBridge = new FakeDesktopBridge(threadId);
    brokenAgain.DesktopState = await fakeBridge.InspectThreadAsync(threadId);
    Assert(brokenAgain.DisplayTitle == "飞书通知（Codex 侧栏）", "没有优先显示 Codex 侧栏标题");
    Assert(brokenAgain.SearchText.Contains("飞书通知（Codex 侧栏）", StringComparison.Ordinal), "侧栏标题没有进入搜索内容");
    Assert(brokenAgain.EffectiveHealth == ThreadHealth.Error, "桌面错误状态没有提升为异常");
    Assert(brokenAgain.HealthLabel == "桌面异常", "桌面错误状态标签不正确");
    Assert(brokenAgain.DisplayDiagnosis.Contains("红色错误状态", StringComparison.Ordinal), "桌面错误诊断不明确");
    var hotRepairService = new HotRepairService(paths, fakeBridge);
    var hotRepairBlocked = false;
    try
    {
        await hotRepairService.RepairAsync(brokenAgain, projectPath, repairMetadata: true);
    }
    catch (NotSupportedException error) when (error.Message.Contains("已停用", StringComparison.Ordinal))
    {
        hotRepairBlocked = true;
    }

    Assert(hotRepairBlocked, "危险的免退出热修复没有被底层阻止");

    var archivedChildPath = Path.Combine(archivedSessionsPath, Path.GetFileName(childRolloutPath));
    File.Move(childRolloutPath, archivedChildPath);
    await using (var connection = new SqliteConnection($"Data Source={paths.StateDatabasePath}"))
    {
        await connection.OpenAsync();
        var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE threads
            SET rollout_path = $rollout_path,
                archived = 1,
                archived_at = 1784396973
            WHERE id = $id
            """;
        command.Parameters.AddWithValue("$rollout_path", archivedChildPath);
        command.Parameters.AddWithValue("$id", childThreadId);
        await command.ExecuteNonQueryAsync();
    }

    var incidentRecovery = new IncidentRecoveryService(paths);
    var recoveryPlan = incidentRecovery.Analyze(manualBackup.Directory, threadId);
    Assert(recoveryPlan.DescendantCount == 1, "事故恢复没有识别唯一子任务");
    Assert(recoveryPlan.Candidates.Count == 1, "事故恢复没有识别错误归档记录");
    var recoveryResult = incidentRecovery.Restore(
        manualBackup.Directory,
        threadId,
        new IncidentRecoverySettings { RequireCodexStopped = false });
    Assert(recoveryResult.RestoredCount == 1, "事故恢复数量不正确");
    Assert(recoveryResult.IntegrityResult == "ok", "事故恢复后的 SQLite 完整性校验失败");
    Assert(File.Exists(childRolloutPath), "事故恢复没有把子任务文件移回 sessions");
    Assert(!File.Exists(archivedChildPath), "事故恢复后 archived_sessions 仍残留子任务文件");
    await using (var connection = new SqliteConnection($"Data Source={paths.StateDatabasePath};Mode=ReadOnly"))
    {
        await connection.OpenAsync();
        var command = connection.CreateCommand();
        command.CommandText = "SELECT rollout_path, archived, archived_at FROM threads WHERE id = $id";
        command.Parameters.AddWithValue("$id", childThreadId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert(await reader.ReadAsync(), "事故恢复后子任务记录缺失");
        Assert(PathUtilities.PathsEqual(reader.GetString(0), childRolloutPath), "事故恢复后的 rollout_path 不正确");
        Assert(reader.GetInt64(1) == 0, "事故恢复后的 archived 不正确");
        Assert(reader.IsDBNull(2), "事故恢复后的 archived_at 未清空");
    }

    Console.WriteLine("SMOKE_TEST_OK");
    Console.WriteLine(recoveryResult.RecoveryBackupDirectory);
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine("SMOKE_TEST_FAILED");
    Console.Error.WriteLine(error);
    return 1;
}
finally
{
    try
    {
        Directory.Delete(root, true);
    }
    catch
    {
    }
}

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

static void AssertThrows<TException>(Action action, string message)
    where TException : Exception
{
    try
    {
        action();
    }
    catch (TException)
    {
        return;
    }

    throw new InvalidOperationException(message);
}

sealed class FakeDesktopBridge : ICodexDesktopBridge
{
    private readonly string _threadId;

    public FakeDesktopBridge(string threadId)
    {
        _threadId = threadId;
    }

    public Task<IReadOnlyDictionary<string, DesktopThreadState>> InspectVisibleThreadsAsync(
        CancellationToken cancellationToken = default)
    {
        IReadOnlyDictionary<string, DesktopThreadState> result = new Dictionary<string, DesktopThreadState>
        {
            [_threadId] = CreateState()
        };
        return Task.FromResult(result);
    }

    public Task<DesktopThreadState?> InspectThreadAsync(
        string threadId,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult<DesktopThreadState?>(
            string.Equals(threadId, _threadId, StringComparison.OrdinalIgnoreCase)
                ? CreateState()
                : null);
    }

    private DesktopThreadState CreateState()
    {
        return new DesktopThreadState
        {
            Id = _threadId,
            HostId = "local",
            Title = "飞书通知（Codex 侧栏）",
            IsVisible = true,
            IsActive = false,
            IsRunning = false,
            IsBusy = false,
            HasCachedError = true
        };
    }
}
