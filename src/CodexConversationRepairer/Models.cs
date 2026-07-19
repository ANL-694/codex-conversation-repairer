namespace CodexConversationRepairer;

public enum ThreadHealth
{
    Healthy,
    Warning,
    Error
}

public sealed class ProjectInfo
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required IReadOnlyList<string> RootPaths { get; init; }
}

public sealed class ThreadAssignment
{
    public string ProjectId { get; init; } = string.Empty;
    public string Cwd { get; init; } = string.Empty;
}

public sealed class ThreadRecord
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string ThreadSource { get; init; }
    public required string AgentPath { get; init; }
    public required bool IsSpawnChild { get; init; }
    public required string CurrentCwd { get; init; }
    public required string RolloutPath { get; init; }
    public required DateTimeOffset UpdatedAt { get; init; }
    public required bool Archived { get; init; }
    public required string CliVersion { get; init; }
    public required ThreadHealth Health { get; init; }
    public required string Diagnosis { get; init; }
    public required string SuggestedCwd { get; init; }
    public string? SessionCwd { get; init; }
    public DesktopThreadState? DesktopState { get; set; }

    public string DisplayTitle => !string.IsNullOrWhiteSpace(DesktopState?.Title)
        ? DesktopState.Title
        : Title;

    public string TaskKindLabel => IsSpawnChild ? "子任务" : "主对话";

    public ThreadHealth EffectiveHealth => DesktopState?.HasCachedError == true
        ? ThreadHealth.Error
        : Health;

    public string HealthLabel => (Health, DesktopState?.HasCachedError) switch
    {
        (_, true) => "桌面异常",
        (ThreadHealth.Error, _) => "异常",
        (ThreadHealth.Warning, _) => "需检查",
        _ => "正常"
    };

    public string UpdatedDisplay => UpdatedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss");

    public string ArchivedLabel => Archived ? "已归档" : "未归档";

    public string DisplayDiagnosis
    {
        get
        {
            var parts = new List<string>();
            if (Diagnosis != "未发现工作目录异常")
            {
                parts.Add(Diagnosis);
            }

            if (DesktopState?.HasCachedError == true)
            {
                parts.Add("Codex 侧栏显示红色错误状态，任务可能无法继续提交消息，请先备份，再使用退出后修复");
            }

            return parts.Count == 0 ? Diagnosis : string.Join("；", parts);
        }
    }

    public string SearchText => string.Join('\n',
        Id,
        DisplayTitle,
        Title,
        ThreadSource,
        AgentPath,
        CurrentCwd,
        SuggestedCwd,
        DisplayDiagnosis,
        RolloutPath);
}

public sealed class DesktopThreadState
{
    public required string Id { get; init; }
    public required string HostId { get; init; }
    public string Title { get; init; } = string.Empty;
    public required bool IsVisible { get; init; }
    public required bool IsActive { get; init; }
    public required bool IsRunning { get; init; }
    public required bool IsBusy { get; init; }
    public required bool HasCachedError { get; init; }
}

public sealed class RepairOptions
{
    public bool RequireCodexStopped { get; init; } = true;
}

public sealed class RepairResult
{
    public required string ThreadId { get; init; }
    public required string OldCwd { get; init; }
    public required string NewCwd { get; init; }
    public required string BackupDirectory { get; init; }
    public required string IntegrityResult { get; init; }
}

public enum HotRepairMode
{
    CacheRefresh,
    MetadataAndCache
}

public enum BackupPurpose
{
    HotRepair,
    Manual
}

public enum BackupKind
{
    ManualConversation,
    HotRepair,
    OfflineRepair,
    RepairerRelease,
    Other
}

public sealed class ThreadSnapshot
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Cwd { get; init; }
    public required string RolloutPath { get; init; }
    public required bool Archived { get; init; }
}

public sealed class DesktopRefreshResult
{
    public required string ModuleUrl { get; init; }
    public required string SenderExport { get; init; }
    public required bool OriginalArchived { get; init; }
    public required DesktopThreadState? FinalDesktopState { get; init; }
}

public sealed record DesktopBridgeProbe(string ModuleUrl, string SenderExport);

public sealed class HotRepairResult
{
    public required string ThreadId { get; init; }
    public required HotRepairMode Mode { get; init; }
    public required string OldCwd { get; init; }
    public required string NewCwd { get; init; }
    public required bool Archived { get; init; }
    public required string BackupDirectory { get; init; }
    public required string IntegrityResult { get; init; }
    public required DesktopRefreshResult DesktopRefresh { get; init; }
}

public sealed record CodexProcessInfo(int Id, string Name, string? Path);

public sealed record CodexStorageSummary(
    long SessionsBytes,
    long ArchivedSessionsBytes,
    long BackupsBytes)
{
    public long TotalBytes => SessionsBytes + ArchivedSessionsBytes + BackupsBytes;
}

public sealed class BackupCatalogItem
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public required BackupKind Kind { get; init; }
    public required long SizeBytes { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required bool IsDirectory { get; init; }
    public required bool IsDeletable { get; init; }
    public string ThreadId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public string Warning { get; init; } = string.Empty;

    public string KindLabel => Kind switch
    {
        BackupKind.ManualConversation => "手动对话备份",
        BackupKind.HotRepair => "热修复备份",
        BackupKind.OfflineRepair => "退出后修复备份",
        BackupKind.RepairerRelease => "修复器旧版",
        _ => "其他备份"
    };

    public string RelatedThread => string.IsNullOrWhiteSpace(Title)
        ? ThreadId
        : string.IsNullOrWhiteSpace(ThreadId)
            ? Title
            : $"{Title} ({ThreadId})";

    public string SizeDisplay => ByteSizeFormatter.Format(SizeBytes);

    public string CreatedDisplay => CreatedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss");

    public string StatusDisplay => !IsDeletable
        ? "禁止删除"
        : Status switch
        {
            "success" => "完整",
            "failed" => "失败残留",
            "complete" => "完整",
            _ => "可管理"
        };
}

public sealed record BackupCatalogSnapshot(
    CodexStorageSummary Storage,
    IReadOnlyList<BackupCatalogItem> Backups);
