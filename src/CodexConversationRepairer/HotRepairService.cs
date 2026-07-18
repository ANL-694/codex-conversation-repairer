using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace CodexConversationRepairer;

public sealed class HotRepairService
{
    private readonly AppPaths _paths;
    private readonly CodexStateStore _stateStore;
    private readonly OnlineBackupService _backupService;
    private readonly ICodexDesktopBridge _desktopBridge;

    public HotRepairService(AppPaths paths, ICodexDesktopBridge desktopBridge)
    {
        _paths = paths;
        _desktopBridge = desktopBridge;
        _stateStore = new CodexStateStore(paths);
        _backupService = new OnlineBackupService(paths, _stateStore);
    }

    public async Task<HotRepairResult> RepairAsync(
        ThreadRecord thread,
        string requestedCwd,
        bool repairMetadata,
        CancellationToken cancellationToken = default)
    {
        var before = await Task.Run(() => _stateStore.ReadThread(thread.Id), cancellationToken);
        var newCwd = repairMetadata
            ? ValidateTargetDirectory(requestedCwd)
            : PathUtilities.NormalizeDisplayPath(before.Cwd);
        await EnsureThreadIsSafeAsync(before, cancellationToken);

        var backup = await _backupService.CreateAsync(before, cancellationToken);
        var rolloutPath = PathUtilities.NormalizeDisplayPath(before.RolloutPath);
        string? stagedSessionPath = null;
        var databaseUpdated = false;
        var sessionUpdated = false;
        DesktopRefreshResult? desktopRefresh = null;

        try
        {
            if (repairMetadata)
            {
                stagedSessionPath = await Task.Run(
                    () => SessionMetadataFile.StageCwdUpdate(rolloutPath, thread.Id, newCwd),
                    cancellationToken);
                await Task.Run(() => _stateStore.UpdateThreadCwd(thread.Id, newCwd), cancellationToken);
                databaseUpdated = true;
                File.Move(stagedSessionPath, rolloutPath, true);
                stagedSessionPath = null;
                sessionUpdated = true;
                VerifyCwd(thread.Id, rolloutPath, newCwd);
            }

            desktopRefresh = await _desktopBridge.RefreshThreadAsync(
                thread.Id,
                before.Archived,
                cancellationToken);
            if (!await _stateStore.WaitForArchivedStateAsync(
                    thread.Id,
                    before.Archived,
                    TimeSpan.FromSeconds(5),
                    cancellationToken))
            {
                throw new InvalidDataException("热修复后未能恢复任务原有归档状态。");
            }

            var after = await Task.Run(() => _stateStore.ReadThread(thread.Id), cancellationToken);
            if (!PathUtilities.PathsEqual(after.Cwd, newCwd))
            {
                throw new InvalidDataException("热修复后的数据库工作目录校验不一致。");
            }

            var integrityResult = await Task.Run(() => _stateStore.RunIntegrityCheck(), cancellationToken);
            if (!string.Equals(integrityResult, "ok", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"数据库完整性校验失败：{integrityResult}");
            }

            var mode = repairMetadata ? HotRepairMode.MetadataAndCache : HotRepairMode.CacheRefresh;
            WriteManifest(
                backup.Directory,
                before,
                newCwd,
                mode,
                integrityResult,
                desktopRefresh,
                "success",
                null);
            return new HotRepairResult
            {
                ThreadId = thread.Id,
                Mode = mode,
                OldCwd = PathUtilities.NormalizeDisplayPath(before.Cwd),
                NewCwd = newCwd,
                Archived = before.Archived,
                BackupDirectory = backup.Directory,
                IntegrityResult = integrityResult,
                DesktopRefresh = desktopRefresh
            };
        }
        catch (Exception error)
        {
            TryDelete(stagedSessionPath);
            if (databaseUpdated)
            {
                TryRestoreDatabaseCwd(thread.Id, before.Cwd);
            }

            if (sessionUpdated)
            {
                TryRestoreSessionFile(backup.Directory, rolloutPath);
            }

            await TryRestoreDesktopStateAsync(thread.Id, before.Archived);
            WriteManifest(
                backup.Directory,
                before,
                newCwd,
                repairMetadata ? HotRepairMode.MetadataAndCache : HotRepairMode.CacheRefresh,
                "not-completed",
                desktopRefresh,
                "failed",
                error.Message);
            throw;
        }
    }

    private async Task EnsureThreadIsSafeAsync(
        ThreadSnapshot thread,
        CancellationToken cancellationToken)
    {
        if (thread.Archived)
        {
            return;
        }

        var desktopState = await _desktopBridge.InspectThreadAsync(thread.Id, cancellationToken);
        if (desktopState is null)
        {
            throw new InvalidOperationException(
                "当前 Codex 侧边栏没有显示该任务，无法确认它是否空闲。请先在 Codex 中展开对应项目，再重试。");
        }

        if (desktopState.IsActive)
        {
            throw new InvalidOperationException(
                "所选任务当前正在 Codex 中打开。请先切换到另一个任务，再执行免退出热修复。");
        }

        if (desktopState.IsRunning || desktopState.IsBusy)
        {
            throw new InvalidOperationException(
                "所选任务仍在运行、加载或等待处理。为避免丢失消息，当前已拒绝热修复。");
        }
    }

    private static string ValidateTargetDirectory(string requestedCwd)
    {
        var newCwd = PathUtilities.NormalizeDisplayPath(requestedCwd);
        if (!PathUtilities.IsAbsoluteWindowsPath(newCwd))
        {
            throw new ArgumentException("请选择有效的绝对项目目录。", nameof(requestedCwd));
        }

        if (!Directory.Exists(newCwd))
        {
            throw new DirectoryNotFoundException($"目标目录不存在：{newCwd}");
        }

        return newCwd;
    }

    private void VerifyCwd(string threadId, string rolloutPath, string expectedCwd)
    {
        var databaseCwd = _stateStore.ReadThread(threadId).Cwd;
        var sessionCwd = SessionMetadataFile.TryReadCwd(rolloutPath);
        if (!PathUtilities.PathsEqual(databaseCwd, expectedCwd) ||
            !PathUtilities.PathsEqual(sessionCwd, expectedCwd))
        {
            throw new InvalidDataException("修复后的数据库与会话 JSONL 校验不一致。");
        }
    }

    private void TryRestoreDatabaseCwd(string threadId, string oldCwd)
    {
        try
        {
            _stateStore.UpdateThreadCwd(threadId, oldCwd);
        }
        catch
        {
        }
    }

    private static void TryRestoreSessionFile(string backupDirectory, string rolloutPath)
    {
        try
        {
            var backupPath = Path.Combine(backupDirectory, Path.GetFileName(rolloutPath));
            OnlineBackupService.CopySharedIfExists(backupPath, rolloutPath);
        }
        catch
        {
        }
    }

    private async Task TryRestoreDesktopStateAsync(string threadId, bool archived)
    {
        try
        {
            if (_stateStore.ReadThread(threadId).Archived != archived)
            {
                await _desktopBridge.SetArchivedStateAsync(threadId, archived);
            }
        }
        catch
        {
        }
    }

    private static void TryDelete(string? path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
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
        ThreadSnapshot thread,
        string newCwd,
        HotRepairMode mode,
        string integrityResult,
        DesktopRefreshResult? desktopRefresh,
        string status,
        string? error)
    {
        var manifest = new
        {
            tool = "Codex 对话修复器",
            toolVersion = AppInfo.Version,
            repairMode = mode.ToString(),
            status,
            threadId = thread.Id,
            title = thread.Title,
            archived = thread.Archived,
            oldCwd = PathUtilities.NormalizeDisplayPath(thread.Cwd),
            newCwd,
            databasePath = _paths.StateDatabasePath,
            sessionPath = thread.RolloutPath,
            integrityResult,
            desktopModule = desktopRefresh?.ModuleUrl,
            desktopSenderExport = desktopRefresh?.SenderExport,
            error,
            createdAt = DateTimeOffset.Now
        };
        var json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        File.WriteAllText(
            Path.Combine(backupDirectory, "repair.json"),
            json,
            new UTF8Encoding(false));
    }
}
