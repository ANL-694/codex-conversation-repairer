using System.Diagnostics;
using System.Management;
using System.Text.RegularExpressions;

namespace CodexConversationRepairer;

public static class CodexProcessDetector
{
    private static readonly HashSet<string> ProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "ChatGPT",
        "Codex",
        "codex",
        "codex-code-mode-host"
    };

    public static IReadOnlyList<CodexProcessInfo> FindRunningProcesses()
    {
        var result = new List<CodexProcessInfo>();
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (!ProcessNames.Contains(process.ProcessName))
                {
                    continue;
                }

                string? path = null;
                try
                {
                    path = process.MainModule?.FileName;
                }
                catch
                {
                }

                result.Add(new CodexProcessInfo(process.Id, process.ProcessName, path));
            }
            finally
            {
                process.Dispose();
            }
        }

        return result.OrderBy(item => item.Name).ThenBy(item => item.Id).ToArray();
    }

    public static int RequestGracefulClose()
    {
        var requested = 0;
        foreach (var process in Process.GetProcessesByName("ChatGPT"))
        {
            try
            {
                if (process.CloseMainWindow())
                {
                    requested++;
                }
            }
            catch
            {
            }
            finally
            {
                process.Dispose();
            }
        }

        return requested;
    }

    public static IReadOnlyList<int> FindRemoteDebuggingPorts()
    {
        var ports = new HashSet<int>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, CommandLine FROM Win32_Process WHERE Name = 'ChatGPT.exe' OR Name = 'Codex.exe'");
            using var processes = searcher.Get();
            foreach (ManagementObject process in processes)
            {
                var commandLine = process["CommandLine"] as string;
                if (string.IsNullOrWhiteSpace(commandLine))
                {
                    continue;
                }

                var match = Regex.Match(
                    commandLine,
                    @"--remote-debugging-port(?:=|\s+)(?<port>\d+)",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (match.Success &&
                    int.TryParse(match.Groups["port"].Value, out var port) &&
                    port is > 0 and <= 65535)
                {
                    ports.Add(port);
                }
            }
        }
        catch
        {
        }

        return ports.Order().ToArray();
    }
}
