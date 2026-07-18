using System.Text.RegularExpressions;

namespace CodexConversationRepairer;

public static partial class PathUtilities
{
    public static string NormalizeDisplayPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var value = path.Trim();
        if (value.StartsWith("\\\\?\\UNC\\", StringComparison.OrdinalIgnoreCase))
        {
            return "\\\\" + value[8..];
        }

        if (value.StartsWith("\\\\?\\", StringComparison.OrdinalIgnoreCase))
        {
            return value[4..];
        }

        return value;
    }

    public static bool IsAbsoluteWindowsPath(string? path)
    {
        var normalized = NormalizeDisplayPath(path);
        return !string.IsNullOrWhiteSpace(normalized) && Path.IsPathFullyQualified(normalized);
    }

    public static bool PathsEqual(string? left, string? right)
    {
        var normalizedLeft = NormalizeDisplayPath(left).TrimEnd('\\', '/');
        var normalizedRight = NormalizeDisplayPath(right).TrimEnd('\\', '/');
        return string.Equals(normalizedLeft, normalizedRight, StringComparison.OrdinalIgnoreCase);
    }

    public static string? ExtractProjectIdFromWindowsAppsPath(string? path)
    {
        var normalized = NormalizeDisplayPath(path);
        var match = WindowsAppsProjectPathRegex().Match(normalized);
        return match.Success ? match.Groups["projectId"].Value : null;
    }

    [GeneratedRegex(@"\\WindowsApps\\.+?\\app\\(?<projectId>[^\\/]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex WindowsAppsProjectPathRegex();
}
