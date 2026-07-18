namespace CodexConversationRepairer;

public static class ConversationBackupPolicy
{
    public static string? GetBlockingReason(ThreadRecord thread)
    {
        ArgumentNullException.ThrowIfNull(thread);
        if (thread.DesktopState?.IsRunning == true || thread.DesktopState?.IsBusy == true)
        {
            return "所选对话仍在生成回复、加载或等待处理。请等待当前任务结束后再备份，避免备份到尚未写完的消息。";
        }

        return null;
    }
}
