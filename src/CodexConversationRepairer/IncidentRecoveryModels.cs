namespace CodexConversationRepairer;

public sealed record IncidentRecoveryCandidate(
    string ThreadId,
    string ArchivedPath,
    string SessionPath);

public sealed record IncidentRecoveryPlan(
    string RootThreadId,
    string BackupDirectory,
    int DescendantCount,
    IReadOnlyList<IncidentRecoveryCandidate> Candidates);

public sealed record IncidentRecoveryResult(
    string RootThreadId,
    int RestoredCount,
    string RecoveryBackupDirectory,
    string IntegrityResult,
    bool AlreadyRestored);

public sealed class IncidentRecoverySettings
{
    public bool RequireCodexStopped { get; init; } = true;
}
