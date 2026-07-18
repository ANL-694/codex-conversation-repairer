using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace CodexConversationRepairer;

public sealed class CodexStateScanner
{
    private readonly AppPaths _paths;

    public CodexStateScanner(AppPaths paths)
    {
        _paths = paths;
    }

    public Task<IReadOnlyList<ThreadRecord>> ScanAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() => Scan(cancellationToken), cancellationToken);
    }

    private IReadOnlyList<ThreadRecord> Scan(CancellationToken cancellationToken)
    {
        if (!File.Exists(_paths.StateDatabasePath))
        {
            throw new FileNotFoundException("未找到 Codex 状态数据库。", _paths.StateDatabasePath);
        }

        var (projects, assignments) = ReadGlobalState();
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _paths.StateDatabasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        connection.Open();

        var columns = ReadThreadColumns(connection);
        var hasSpawnEdges = TableExists(connection, "thread_spawn_edges");
        var updatedExpression = columns.Contains("updated_at_ms")
            ? "CASE WHEN updated_at_ms IS NOT NULL AND updated_at_ms > 0 THEN updated_at_ms ELSE updated_at * 1000 END"
            : "updated_at * 1000";
        var threadSourceExpression = columns.Contains("thread_source")
            ? "COALESCE(thread_source, '')"
            : "''";
        var agentPathExpression = columns.Contains("agent_path")
            ? "COALESCE(agent_path, '')"
            : "''";
        var spawnChildExpression = hasSpawnEdges
            ? "CASE WHEN EXISTS (SELECT 1 FROM thread_spawn_edges edge WHERE edge.child_thread_id = threads.id) THEN 1 ELSE 0 END"
            : "0";

        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT id, title, cwd, rollout_path, archived, cli_version, {updatedExpression} AS updated_ms,
                   {threadSourceExpression} AS thread_source,
                   {agentPathExpression} AS agent_path,
                   {spawnChildExpression} AS is_spawn_child
            FROM threads
            ORDER BY updated_ms DESC
            """;

        var records = new List<ThreadRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = reader.GetString(0);
            var title = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
            var cwd = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
            var rolloutPath = reader.IsDBNull(3) ? string.Empty : reader.GetString(3);
            var archived = !reader.IsDBNull(4) && reader.GetInt64(4) != 0;
            var cliVersion = reader.IsDBNull(5) ? string.Empty : reader.GetString(5);
            var updatedMs = reader.IsDBNull(6) ? 0 : reader.GetInt64(6);
            var threadSource = reader.IsDBNull(7) ? string.Empty : reader.GetString(7);
            var agentPath = reader.IsDBNull(8) ? string.Empty : reader.GetString(8);
            var isSpawnChild = !reader.IsDBNull(9) && reader.GetInt64(9) != 0;
            assignments.TryGetValue(id, out var assignment);

            records.Add(BuildRecord(
                id,
                title,
                cwd,
                rolloutPath,
                archived,
                cliVersion,
                updatedMs,
                threadSource,
                agentPath,
                isSpawnChild,
                projects,
                assignment));
        }

        return records;
    }

    private static ThreadRecord BuildRecord(
        string id,
        string title,
        string cwd,
        string rolloutPath,
        bool archived,
        string cliVersion,
        long updatedMs,
        string threadSource,
        string agentPath,
        bool isSpawnChild,
        IReadOnlyDictionary<string, ProjectInfo> projects,
        ThreadAssignment? assignment)
    {
        var reasons = new List<string>();
        var health = ThreadHealth.Healthy;
        var normalizedCwd = PathUtilities.NormalizeDisplayPath(cwd);
        var normalizedRollout = PathUtilities.NormalizeDisplayPath(rolloutPath);
        var suggestedCwd = FindSuggestedCwd(normalizedCwd, projects, assignment);
        string? sessionCwd = null;

        if (string.IsNullOrWhiteSpace(normalizedRollout) || !File.Exists(normalizedRollout))
        {
            AddIssue(reasons, "会话 JSONL 文件不存在", ref health, ThreadHealth.Error);
        }

        if (projects.ContainsKey(normalizedCwd))
        {
            AddIssue(reasons, "工作目录被错误写成项目 ID", ref health, ThreadHealth.Error);
        }
        else if (Guid.TryParse(normalizedCwd, out _))
        {
            AddIssue(reasons, "工作目录是 UUID，不是磁盘路径", ref health, ThreadHealth.Error);
        }
        else if (PathUtilities.ExtractProjectIdFromWindowsAppsPath(normalizedCwd) is { } embeddedProjectId)
        {
            AddIssue(reasons, "工作目录被错误解析到 WindowsApps 安装目录", ref health, ThreadHealth.Error);
            if (projects.TryGetValue(embeddedProjectId, out var embeddedProject))
            {
                suggestedCwd = embeddedProject.RootPaths.FirstOrDefault() ?? suggestedCwd;
            }
        }
        else if (!PathUtilities.IsAbsoluteWindowsPath(normalizedCwd))
        {
            AddIssue(reasons, "工作目录不是有效的绝对路径", ref health, ThreadHealth.Error);
        }
        else if (!Directory.Exists(normalizedCwd))
        {
            AddIssue(reasons, "工作目录当前不存在", ref health, ThreadHealth.Warning);
        }

        if (File.Exists(normalizedRollout))
        {
            sessionCwd = SessionMetadataFile.TryReadCwd(normalizedRollout);
            if (!string.IsNullOrWhiteSpace(sessionCwd))
            {
                if (projects.ContainsKey(sessionCwd) || Guid.TryParse(sessionCwd, out _))
                {
                    AddIssue(reasons, "会话 JSONL 中的工作目录也被写成项目 ID", ref health, ThreadHealth.Error);
                }
                else if (PathUtilities.IsAbsoluteWindowsPath(sessionCwd) && string.IsNullOrWhiteSpace(suggestedCwd))
                {
                    suggestedCwd = PathUtilities.NormalizeDisplayPath(sessionCwd);
                }

                if (!PathUtilities.PathsEqual(cwd, sessionCwd))
                {
                    AddIssue(reasons, "数据库与会话 JSONL 的工作目录不一致", ref health, ThreadHealth.Warning);
                }
            }
        }

        if (string.IsNullOrWhiteSpace(suggestedCwd) && PathUtilities.IsAbsoluteWindowsPath(normalizedCwd))
        {
            suggestedCwd = normalizedCwd;
        }

        var updatedAt = updatedMs > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(updatedMs)
            : DateTimeOffset.MinValue;

        return new ThreadRecord
        {
            Id = id,
            Title = string.IsNullOrWhiteSpace(title) ? "（无标题）" : title,
            ThreadSource = threadSource,
            AgentPath = agentPath,
            IsSpawnChild = isSpawnChild,
            CurrentCwd = cwd,
            RolloutPath = rolloutPath,
            UpdatedAt = updatedAt,
            Archived = archived,
            CliVersion = cliVersion,
            Health = health,
            Diagnosis = reasons.Count == 0 ? "未发现工作目录异常" : string.Join("；", reasons.Distinct()),
            SuggestedCwd = suggestedCwd,
            SessionCwd = sessionCwd
        };
    }

    private (Dictionary<string, ProjectInfo> Projects, Dictionary<string, ThreadAssignment> Assignments) ReadGlobalState()
    {
        var projects = new Dictionary<string, ProjectInfo>(StringComparer.OrdinalIgnoreCase);
        var assignments = new Dictionary<string, ThreadAssignment>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(_paths.GlobalStatePath))
        {
            return (projects, assignments);
        }

        using var document = JsonDocument.Parse(File.ReadAllText(_paths.GlobalStatePath, System.Text.Encoding.UTF8));
        var root = document.RootElement;
        if (root.TryGetProperty("local-projects", out var localProjects) && localProjects.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in localProjects.EnumerateObject())
            {
                var project = property.Value;
                var name = project.TryGetProperty("name", out var nameElement)
                    ? nameElement.GetString() ?? property.Name
                    : property.Name;
                var rootPaths = project.TryGetProperty("rootPaths", out var pathsElement) && pathsElement.ValueKind == JsonValueKind.Array
                    ? pathsElement.EnumerateArray()
                        .Select(value => PathUtilities.NormalizeDisplayPath(value.GetString()))
                        .Where(value => !string.IsNullOrWhiteSpace(value))
                        .ToArray()
                    : [];
                projects[property.Name] = new ProjectInfo
                {
                    Id = property.Name,
                    Name = name,
                    RootPaths = rootPaths
                };
            }
        }

        if (root.TryGetProperty("thread-project-assignments", out var assignmentObject) && assignmentObject.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in assignmentObject.EnumerateObject())
            {
                var assignment = property.Value;
                assignments[property.Name] = new ThreadAssignment
                {
                    ProjectId = assignment.TryGetProperty("projectId", out var projectId)
                        ? projectId.GetString() ?? string.Empty
                        : string.Empty,
                    Cwd = assignment.TryGetProperty("cwd", out var cwd)
                        ? PathUtilities.NormalizeDisplayPath(cwd.GetString())
                        : string.Empty
                };
            }
        }

        return (projects, assignments);
    }

    private static HashSet<string> ReadThreadColumns(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA table_info(threads)";
        using var reader = command.ExecuteReader();
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            columns.Add(reader.GetString(1));
        }

        return columns;
    }

    private static bool TableExists(SqliteConnection connection, string tableName)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name LIMIT 1";
        command.Parameters.AddWithValue("$name", tableName);
        return command.ExecuteScalar() is not null;
    }

    private static string FindSuggestedCwd(
        string currentCwd,
        IReadOnlyDictionary<string, ProjectInfo> projects,
        ThreadAssignment? assignment)
    {
        if (assignment is not null)
        {
            if (PathUtilities.IsAbsoluteWindowsPath(assignment.Cwd))
            {
                return assignment.Cwd;
            }

            if (projects.TryGetValue(assignment.ProjectId, out var assignedProject))
            {
                return assignedProject.RootPaths.FirstOrDefault() ?? string.Empty;
            }
        }

        if (projects.TryGetValue(currentCwd, out var directProject))
        {
            return directProject.RootPaths.FirstOrDefault() ?? string.Empty;
        }

        var embeddedProjectId = PathUtilities.ExtractProjectIdFromWindowsAppsPath(currentCwd);
        return embeddedProjectId is not null && projects.TryGetValue(embeddedProjectId, out var embeddedProject)
            ? embeddedProject.RootPaths.FirstOrDefault() ?? string.Empty
            : string.Empty;
    }

    private static void AddIssue(
        ICollection<string> reasons,
        string reason,
        ref ThreadHealth current,
        ThreadHealth severity)
    {
        reasons.Add(reason);
        if (severity > current)
        {
            current = severity;
        }
    }
}
