using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CodexConversationRepairer;

public static class SessionMetadataFile
{
    private const int MaximumFirstLineBytes = 64 * 1024 * 1024;

    public static string? TryReadCwd(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var firstLine = ReadFirstLine(stream);
            using var document = JsonDocument.Parse(firstLine.JsonBytes);
            var root = document.RootElement;
            if (!root.TryGetProperty("type", out var type) || type.GetString() != "session_meta")
            {
                return null;
            }

            return root.TryGetProperty("payload", out var payload) &&
                   payload.TryGetProperty("cwd", out var cwd)
                ? cwd.GetString()
                : null;
        }
        catch
        {
            return null;
        }
    }

    public static string StageCwdUpdate(string path, string expectedThreadId, string newCwd)
    {
        using var input = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        var firstLine = ReadFirstLine(input);
        var root = JsonNode.Parse(firstLine.JsonBytes) as JsonObject
            ?? throw new InvalidDataException("会话首行不是有效的 JSON 对象。");

        if (!string.Equals(root["type"]?.GetValue<string>(), "session_meta", StringComparison.Ordinal))
        {
            throw new InvalidDataException("会话首行不是 session_meta。");
        }

        var payload = root["payload"] as JsonObject
            ?? throw new InvalidDataException("session_meta 缺少 payload。");
        var actualThreadId = payload["id"]?.GetValue<string>() ?? payload["session_id"]?.GetValue<string>();
        if (!string.Equals(actualThreadId, expectedThreadId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("会话文件 ID 与所选对话不一致，已拒绝修复。");
        }

        payload["cwd"] = newCwd;
        var json = root.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = false,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });

        var tempPath = path + ".repair-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            if (firstLine.HasUtf8Bom)
            {
                output.Write(Encoding.UTF8.Preamble);
            }

            output.Write(Encoding.UTF8.GetBytes(json));
            output.Write(firstLine.NewLineBytes);
            input.CopyTo(output);
            output.Flush(true);
            return tempPath;
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    private static FirstLine ReadFirstLine(FileStream stream)
    {
        using var line = new MemoryStream();
        var buffer = new byte[64 * 1024];
        byte[] newLineBytes = [];

        while (true)
        {
            var chunkStart = stream.Position;
            var count = stream.Read(buffer, 0, buffer.Length);
            if (count == 0)
            {
                break;
            }

            var lineFeedIndex = Array.IndexOf(buffer, (byte)'\n', 0, count);
            if (lineFeedIndex >= 0)
            {
                line.Write(buffer, 0, lineFeedIndex);
                stream.Position = chunkStart + lineFeedIndex + 1;
                newLineBytes = lineFeedIndex > 0 && buffer[lineFeedIndex - 1] == (byte)'\r'
                    ? [(byte)'\r', (byte)'\n']
                    : [(byte)'\n'];
                break;
            }

            line.Write(buffer, 0, count);
            if (line.Length > MaximumFirstLineBytes)
            {
                throw new InvalidDataException("会话首行超过 64 MB，已拒绝自动修改。");
            }
        }

        var bytes = line.ToArray();
        if (newLineBytes.Length == 2 && bytes.Length > 0 && bytes[^1] == (byte)'\r')
        {
            Array.Resize(ref bytes, bytes.Length - 1);
        }

        var hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var jsonBytes = hasBom ? bytes[3..] : bytes;
        if (jsonBytes.Length == 0)
        {
            throw new InvalidDataException("会话文件为空。");
        }

        return new FirstLine(jsonBytes, newLineBytes, hasBom);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private sealed record FirstLine(byte[] JsonBytes, byte[] NewLineBytes, bool HasUtf8Bom);
}
