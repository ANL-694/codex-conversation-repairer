using System.Text.Json;
using FileSystem = Microsoft.VisualBasic.FileIO.FileSystem;
using RecycleOption = Microsoft.VisualBasic.FileIO.RecycleOption;
using UICancelOption = Microsoft.VisualBasic.FileIO.UICancelOption;
using UIOption = Microsoft.VisualBasic.FileIO.UIOption;

namespace CodexConversationRepairer;

public sealed class BackupCatalogService
{
    private readonly AppPaths _paths;

    public BackupCatalogService(AppPaths paths)
    {
        _paths = paths;
    }

    public Task<BackupCatalogSnapshot> ScanAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() => Scan(cancellationToken), cancellationToken);
    }

    public Task MoveToRecycleBinAsync(
        string candidatePath,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var validatedPath = ValidateBackupItemPath(candidatePath);
            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(validatedPath))
            {
                FileSystem.DeleteDirectory(
                    validatedPath,
                    UIOption.OnlyErrorDialogs,
                    RecycleOption.SendToRecycleBin,
                    UICancelOption.ThrowException);
            }
            else
            {
                FileSystem.DeleteFile(
                    validatedPath,
                    UIOption.OnlyErrorDialogs,
                    RecycleOption.SendToRecycleBin,
                    UICancelOption.ThrowException);
            }
        }, cancellationToken);
    }

    public string ValidateBackupItemPath(string candidatePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(candidatePath);
        var backupRoot = Path.GetFullPath(_paths.BackupsDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var candidate = Path.GetFullPath(candidatePath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (string.Equals(candidate, backupRoot, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetDirectoryName(candidate), backupRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "安全保护已拒绝该路径：只能清理 .codex\\backups 的直接子项。");
        }

        if (!Directory.Exists(candidate) && !File.Exists(candidate))
        {
            throw new FileNotFoundException("所选备份已经不存在。", candidate);
        }

        EnsureNoReparsePoints(candidate);
        return candidate;
    }

    private BackupCatalogSnapshot Scan(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_paths.BackupsDirectory);
        var backups = new List<BackupCatalogItem>();
        foreach (var entry in Directory.EnumerateFileSystemEntries(
                     _paths.BackupsDirectory,
                     "*",
                     System.IO.SearchOption.TopDirectoryOnly))
        {
            cancellationToken.ThrowIfCancellationRequested();
            backups.Add(CreateCatalogItem(entry, cancellationToken));
        }

        backups.Sort((left, right) => right.CreatedAt.CompareTo(left.CreatedAt));
        var storage = new CodexStorageSummary(
            GetPathSize(_paths.SessionsDirectory, cancellationToken),
            GetPathSize(_paths.ArchivedSessionsDirectory, cancellationToken),
            backups.Sum(item => item.SizeBytes));
        return new BackupCatalogSnapshot(storage, backups);
    }

    private static BackupCatalogItem CreateCatalogItem(
        string entryPath,
        CancellationToken cancellationToken)
    {
        var attributes = File.GetAttributes(entryPath);
        var isDirectory = attributes.HasFlag(FileAttributes.Directory);
        var isReparsePoint = attributes.HasFlag(FileAttributes.ReparsePoint);
        var metadata = ReadMetadata(entryPath, isDirectory);
        var createdAt = metadata.CreatedAt ?? GetCreatedAt(entryPath, isDirectory);
        var kind = DetermineKind(Path.GetFileName(entryPath), metadata);
        return new BackupCatalogItem
        {
            Name = Path.GetFileName(entryPath),
            FullPath = Path.GetFullPath(entryPath),
            Kind = kind,
            SizeBytes = isReparsePoint ? 0 : GetPathSize(entryPath, cancellationToken),
            CreatedAt = createdAt,
            IsDirectory = isDirectory,
            IsDeletable = !isReparsePoint,
            ThreadId = metadata.ThreadId,
            Title = metadata.Title,
            Status = metadata.Status,
            Warning = isReparsePoint
                ? "检测到重解析点，工具不会删除该项。"
                : metadata.Warning
        };
    }

    private static BackupKind DetermineKind(string name, BackupMetadata metadata)
    {
        if (string.Equals(metadata.Purpose, nameof(BackupPurpose.Manual), StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("conversation-manual-backup-", StringComparison.OrdinalIgnoreCase))
        {
            return BackupKind.ManualConversation;
        }

        if (string.Equals(metadata.Purpose, nameof(BackupPurpose.HotRepair), StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("conversation-hot-repair-", StringComparison.OrdinalIgnoreCase))
        {
            return BackupKind.HotRepair;
        }

        if (name.StartsWith("conversation-repair-", StringComparison.OrdinalIgnoreCase))
        {
            return BackupKind.OfflineRepair;
        }

        if (name.StartsWith("conversation-repairer-release-", StringComparison.OrdinalIgnoreCase))
        {
            return BackupKind.RepairerRelease;
        }

        return BackupKind.Other;
    }

    private static BackupMetadata ReadMetadata(string entryPath, bool isDirectory)
    {
        if (!isDirectory)
        {
            return BackupMetadata.Empty;
        }

        var backupManifest = Path.Combine(entryPath, "backup.json");
        var repairManifest = Path.Combine(entryPath, "repair.json");
        var manifestPath = File.Exists(backupManifest)
            ? backupManifest
            : File.Exists(repairManifest)
                ? repairManifest
                : null;
        if (manifestPath is null)
        {
            return BackupMetadata.Empty;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
            var root = document.RootElement;
            return new BackupMetadata(
                GetString(root, "backupPurpose"),
                GetString(root, "threadId"),
                GetString(root, "title"),
                GetString(root, "status"),
                GetDateTimeOffset(root, "createdAt"),
                string.Empty);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return BackupMetadata.Empty with { Warning = $"清单无法读取：{error.Message}" };
        }
    }

    private static string GetString(JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
    }

    private static DateTimeOffset? GetDateTimeOffset(JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out var value) &&
               value.ValueKind == JsonValueKind.String &&
               DateTimeOffset.TryParse(value.GetString(), out var parsed)
            ? parsed
            : null;
    }

    private static DateTimeOffset GetCreatedAt(string path, bool isDirectory)
    {
        var localTime = isDirectory
            ? new DirectoryInfo(path).CreationTime
            : new FileInfo(path).CreationTime;
        return new DateTimeOffset(localTime);
    }

    private static long GetPathSize(string path, CancellationToken cancellationToken)
    {
        if (File.Exists(path))
        {
            return new FileInfo(path).Length;
        }

        if (!Directory.Exists(path))
        {
            return 0;
        }

        long total = 0;
        var pending = new Stack<string>();
        pending.Push(path);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop();
            string[] entries;
            try
            {
                entries = Directory.GetFileSystemEntries(
                    current,
                    "*",
                    System.IO.SearchOption.TopDirectoryOnly);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var attributes = File.GetAttributes(entry);
                    if (attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        continue;
                    }

                    if (attributes.HasFlag(FileAttributes.Directory))
                    {
                        pending.Push(entry);
                    }
                    else
                    {
                        total += new FileInfo(entry).Length;
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                }
            }
        }

        return total;
    }

    private static void EnsureNoReparsePoints(string candidate)
    {
        var attributes = File.GetAttributes(candidate);
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new InvalidOperationException("安全保护已拒绝重解析点备份。");
        }

        if (!attributes.HasFlag(FileAttributes.Directory))
        {
            return;
        }

        var pending = new Stack<string>();
        pending.Push(candidate);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            foreach (var entry in Directory.GetFileSystemEntries(
                         current,
                         "*",
                         System.IO.SearchOption.TopDirectoryOnly))
            {
                var entryAttributes = File.GetAttributes(entry);
                if (entryAttributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    throw new InvalidOperationException(
                        "安全保护发现备份内部包含重解析点，当前不会删除该项。");
                }

                if (entryAttributes.HasFlag(FileAttributes.Directory))
                {
                    pending.Push(entry);
                }
            }
        }
    }

    private sealed record BackupMetadata(
        string Purpose,
        string ThreadId,
        string Title,
        string Status,
        DateTimeOffset? CreatedAt,
        string Warning)
    {
        public static BackupMetadata Empty { get; } = new(
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            null,
            string.Empty);
    }
}
