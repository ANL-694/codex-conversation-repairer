namespace CodexConversationRepairer;

public sealed class HotRepairService
{
    public const string DisabledReason =
        "当前 ChatGPT 版本的归档接口会递归影响子任务，免退出热修复已停用。" +
        "请先备份，再使用退出后修复。";

    public HotRepairService(AppPaths paths, ICodexDesktopBridge desktopBridge)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(desktopBridge);
    }

    public Task<HotRepairResult> RepairAsync(
        ThreadRecord thread,
        string requestedCwd,
        bool repairMetadata,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(thread);
        return Task.FromException<HotRepairResult>(new NotSupportedException(DisabledReason));
    }
}
