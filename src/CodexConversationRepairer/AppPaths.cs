namespace CodexConversationRepairer;

public sealed class AppPaths
{
    public AppPaths(string codexHome)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(codexHome);
        CodexHome = Path.GetFullPath(codexHome);
    }

    public static AppPaths Default => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".codex"));

    public string CodexHome { get; }

    public string StateDatabasePath => Path.Combine(CodexHome, "state_5.sqlite");

    public string GlobalStatePath => Path.Combine(CodexHome, ".codex-global-state.json");

    public string SessionsDirectory => Path.Combine(CodexHome, "sessions");

    public string ArchivedSessionsDirectory => Path.Combine(CodexHome, "archived_sessions");

    public string BackupsDirectory => Path.Combine(CodexHome, "backups");
}
