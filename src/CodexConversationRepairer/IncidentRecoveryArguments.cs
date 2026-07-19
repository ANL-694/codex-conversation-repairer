namespace CodexConversationRepairer;

public sealed record IncidentRecoveryOptions(
    string BackupDirectory,
    string RootThreadId,
    bool RestartChatGpt);

public static class IncidentRecoveryArguments
{
    private const string RecoverySwitch = "--restore-incident";

    public static bool IsRecoveryRequest(IReadOnlyList<string> args)
    {
        return args.Any(argument =>
            string.Equals(argument, RecoverySwitch, StringComparison.OrdinalIgnoreCase));
    }

    public static bool TryParse(
        IReadOnlyList<string> args,
        out IncidentRecoveryOptions? options,
        out string error)
    {
        options = null;
        error = string.Empty;
        var recoveryIndex = FindIndex(args, RecoverySwitch);
        if (recoveryIndex < 0 || recoveryIndex + 1 >= args.Count)
        {
            error = "缺少事故前备份目录。";
            return false;
        }

        var rootIndex = FindIndex(args, "--root-thread");
        if (rootIndex < 0 || rootIndex + 1 >= args.Count)
        {
            error = "缺少根任务 ID。";
            return false;
        }

        var backupDirectory = args[recoveryIndex + 1];
        var rootThreadId = args[rootIndex + 1];
        if (!Guid.TryParse(rootThreadId, out _))
        {
            error = "根任务 ID 不是有效的 UUID。";
            return false;
        }

        options = new IncidentRecoveryOptions(
            backupDirectory,
            rootThreadId,
            !args.Any(argument =>
                string.Equals(argument, "--no-restart", StringComparison.OrdinalIgnoreCase)));
        return true;
    }

    private static int FindIndex(IReadOnlyList<string> args, string value)
    {
        for (var index = 0; index < args.Count; index++)
        {
            if (string.Equals(args[index], value, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return -1;
    }
}
