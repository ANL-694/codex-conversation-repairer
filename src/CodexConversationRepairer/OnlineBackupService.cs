using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace CodexConversationRepairer;

public sealed record OnlineBackupResult(
    string Directory,
    string IntegrityResult,
    long SessionBytes,
    string SessionSha256);

public sealed class OnlineBackupService
{
    private readonly AppPaths _paths;
    private readonly CodexStateStore _stateStore;

    public OnlineBackupService(AppPaths paths, CodexStateStore stateStore)
    {
        _paths = paths;
        _stateStore = stateStore;
    }

    public Task<OnlineBackupResult> CreateAsync(
        ThreadSnapshot thread,
        CancellationToken cancellationToken = default)
    {
        return CreateAsync(thread, BackupPurpose.HotRepair, cancellationToken);
    }

    public Task<OnlineBackupResult> CreateAsync(
        ThreadSnapshot thread,
        BackupPurpose purpose,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => Create(thread, purpose, cancellationToken), cancellationToken);
    }

    public Task<OnlineBackupResult> CreateManualAsync(
        ThreadRecord thread,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(thread);
        return Task.Run(() =>
        {
            var current = _stateStore.ReadThread(thread.Id);
            var snapshot = new ThreadSnapshot
            {
                Id = current.Id,
                Title = thread.DisplayTitle,
                Cwd = current.Cwd,
                RolloutPath = current.RolloutPath,
                Archived = current.Archived
            };
            return Create(snapshot, BackupPurpose.Manual, cancellationToken);
        }, cancellationToken);
    }

    private OnlineBackupResult Create(
        ThreadSnapshot thread,
        BackupPurpose purpose,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(_paths.BackupsDirectory);
        var prefix = purpose == BackupPurpose.Manual
            ? "conversation-manual-backup"
            : "conversation-hot-repair";
        var backupDirectory = Path.Combine(
            _paths.BackupsDirectory,
            $"{prefix}-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{thread.Id}");
        Directory.CreateDirectory(backupDirectory);

        var rolloutPath = PathUtilities.NormalizeDisplayPath(thread.RolloutPath);
        var integrityResult = "not-completed";
        var sessionBytes = 0L;
        var sessionSha256 = string.Empty;
        try
        {
            var databaseBackupPath = Path.Combine(backupDirectory, "state_5.sqlite");
            _stateStore.CreateConsistentBackup(databaseBackupPath);
            cancellationToken.ThrowIfCancellationRequested();

            CopySharedIfExists(
                _paths.StateDatabasePath + "-wal",
                Path.Combine(backupDirectory, "state_5.sqlite-live-wal"));
            CopySharedIfExists(
                _paths.StateDatabasePath + "-shm",
                Path.Combine(backupDirectory, "state_5.sqlite-live-shm"));
            CopySharedIfExists(
                _paths.GlobalStatePath,
                Path.Combine(backupDirectory, ".codex-global-state.json"));

            if (!File.Exists(rolloutPath))
            {
                throw new FileNotFoundException("所选对话的会话 JSONL 不存在。", rolloutPath);
            }

            var sessionBackupPath = Path.Combine(backupDirectory, Path.GetFileName(rolloutPath));
            sessionBytes = CopySharedSnapshot(rolloutPath, sessionBackupPath, cancellationToken);
            sessionSha256 = ComputeSha256(sessionBackupPath, cancellationToken);

            integrityResult = _stateStore.RunIntegrityCheck(databaseBackupPath);
            if (!string.Equals(integrityResult, "ok", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"在线备份完整性校验失败：{integrityResult}");
            }

            WriteBackupManifest(
                backupDirectory,
                thread,
                purpose,
                rolloutPath,
                sessionBytes,
                sessionSha256,
                integrityResult,
                "complete",
                null);
            return new OnlineBackupResult(
                backupDirectory,
                integrityResult,
                sessionBytes,
                sessionSha256);
        }
        catch (Exception error)
        {
            TryWriteFailureManifest(
                backupDirectory,
                thread,
                purpose,
                rolloutPath,
                sessionBytes,
                sessionSha256,
                integrityResult,
                error.Message);
            throw;
        }
    }

    public static void CopySharedIfExists(string source, string destination)
    {
        if (!File.Exists(source))
        {
            return;
        }

        CopySharedSnapshot(source, destination, CancellationToken.None);
    }

    private static long CopySharedSnapshot(
        string source,
        string destination,
        CancellationToken cancellationToken)
    {
        using var input = new FileStream(
            source,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        var snapshotLength = input.Length;
        using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.Read);
        var buffer = ArrayPool<byte>.Shared.Rent(1024 * 1024);
        try
        {
            var remaining = snapshotLength;
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var requested = (int)Math.Min(buffer.Length, remaining);
                var read = input.Read(buffer, 0, requested);
                if (read == 0)
                {
                    throw new EndOfStreamException($"备份期间源文件长度发生变化：{source}");
                }

                output.Write(buffer, 0, read);
                remaining -= read;
            }

            output.Flush(true);
            return snapshotLength;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static string ComputeSha256(string path, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(1024 * 1024);
        try
        {
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, read);
            }

            return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private void WriteBackupManifest(
        string backupDirectory,
        ThreadSnapshot thread,
        BackupPurpose purpose,
        string rolloutPath,
        long sessionBytes,
        string sessionSha256,
        string integrityResult,
        string status,
        string? error)
    {
        var manifest = new
        {
            schemaVersion = 1,
            tool = "Codex 对话修复器",
            toolVersion = AppInfo.Version,
            backupPurpose = purpose.ToString(),
            status,
            threadId = thread.Id,
            title = thread.Title,
            cwd = PathUtilities.NormalizeDisplayPath(thread.Cwd),
            archived = thread.Archived,
            databasePath = _paths.StateDatabasePath,
            sessionPath = rolloutPath,
            sessionFileName = Path.GetFileName(rolloutPath),
            sessionSizeBytes = sessionBytes,
            sessionSha256,
            integrityResult,
            error,
            createdAt = DateTimeOffset.Now
        };
        var json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        File.WriteAllText(
            Path.Combine(backupDirectory, "backup.json"),
            json,
            new UTF8Encoding(false));
    }

    private void TryWriteFailureManifest(
        string backupDirectory,
        ThreadSnapshot thread,
        BackupPurpose purpose,
        string rolloutPath,
        long sessionBytes,
        string sessionSha256,
        string integrityResult,
        string error)
    {
        try
        {
            WriteBackupManifest(
                backupDirectory,
                thread,
                purpose,
                rolloutPath,
                sessionBytes,
                sessionSha256,
                integrityResult,
                "failed",
                error);
        }
        catch
        {
        }
    }
}
