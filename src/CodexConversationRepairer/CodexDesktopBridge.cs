using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodexConversationRepairer;

public interface ICodexDesktopBridge
{
    Task<IReadOnlyDictionary<string, DesktopThreadState>> InspectVisibleThreadsAsync(
        CancellationToken cancellationToken = default);

    Task<DesktopThreadState?> InspectThreadAsync(
        string threadId,
        CancellationToken cancellationToken = default);

    Task<DesktopRefreshResult> RefreshThreadAsync(
        string threadId,
        bool originalArchived,
        CancellationToken cancellationToken = default);

    Task SetArchivedStateAsync(
        string threadId,
        bool archived,
        CancellationToken cancellationToken = default);
}

public sealed class CodexDesktopBridge : ICodexDesktopBridge
{
    private const string RequestModuleMarker = "/assets/broadcast-query-cache-invalidation-";
    private static readonly HttpClient HttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(2)
    };
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<DesktopBridgeProbe> ProbeAsync(CancellationToken cancellationToken = default)
    {
        await using var session = await OpenSessionAsync(cancellationToken);
        var sender = await session.FindRequestSenderAsync(cancellationToken);
        return new DesktopBridgeProbe(sender.ModuleUrl, sender.ExportName);
    }

    public async Task<IReadOnlyDictionary<string, DesktopThreadState>> InspectVisibleThreadsAsync(
        CancellationToken cancellationToken = default)
    {
        await using var session = await OpenSessionAsync(cancellationToken);
        return await InspectVisibleThreadsAsync(session, cancellationToken);
    }

    public async Task<DesktopThreadState?> InspectThreadAsync(
        string threadId,
        CancellationToken cancellationToken = default)
    {
        var states = await InspectVisibleThreadsAsync(cancellationToken);
        return states.GetValueOrDefault(threadId);
    }

    public async Task<DesktopRefreshResult> RefreshThreadAsync(
        string threadId,
        bool originalArchived,
        CancellationToken cancellationToken = default)
    {
        await using var session = await OpenSessionAsync(cancellationToken);
        var sender = await session.FindRequestSenderAsync(cancellationToken);
        var moduleUrl = JsonSerializer.Serialize(sender.ModuleUrl);
        var senderExport = JsonSerializer.Serialize(sender.ExportName);
        var serializedThreadId = JsonSerializer.Serialize(threadId);
        var archivedValue = originalArchived ? "true" : "false";
        var expression = $$"""
            (async () => {
              const module = await import({{moduleUrl}});
              const send = module[{{senderExport}}];
              if (typeof send !== "function") {
                throw new Error("Codex request sender export is unavailable");
              }
              const threadId = {{serializedThreadId}};
              const originalArchived = {{archivedValue}};
              const delay = (milliseconds) => new Promise((resolve) => setTimeout(resolve, milliseconds));
              let primaryError = "";
              let oppositeApplied = false;
              let finalApplied = false;
              try {
                if (originalArchived) {
                  await send("unarchive-conversation", {
                    hostId: "local",
                    conversationId: threadId,
                    restorePinnedPosition: true,
                  });
                  oppositeApplied = true;
                  await delay(500);
                  await send("hydrate-background-threads", { hostId: "local", threadIds: [threadId] });
                  await send("archive-conversation", {
                    hostId: "local",
                    conversationId: threadId,
                    source: "dynamic_tool",
                  });
                  finalApplied = true;
                } else {
                  await send("hydrate-background-threads", { hostId: "local", threadIds: [threadId] });
                  await send("archive-conversation", {
                    hostId: "local",
                    conversationId: threadId,
                    source: "dynamic_tool",
                  });
                  oppositeApplied = true;
                  await delay(500);
                  await send("unarchive-conversation", {
                    hostId: "local",
                    conversationId: threadId,
                    restorePinnedPosition: true,
                  });
                  finalApplied = true;
                }
              } catch (error) {
                primaryError = String(error?.stack || error);
              }

              let restoreError = "";
              for (let attempt = 0; oppositeApplied && !finalApplied && attempt < 3; attempt += 1) {
                try {
                  if (originalArchived) {
                    await send("archive-conversation", {
                      hostId: "local",
                      conversationId: threadId,
                      source: "dynamic_tool",
                    });
                  } else {
                    await send("unarchive-conversation", {
                      hostId: "local",
                      conversationId: threadId,
                      restorePinnedPosition: true,
                    });
                  }
                  restoreError = "";
                  finalApplied = true;
                  break;
                } catch (error) {
                  restoreError = String(error?.stack || error);
                  await delay(350 * (attempt + 1));
                }
              }
              await delay(900);
              return { primaryError, restoreError };
            })()
            """;

        var response = await session.EvaluateAsync(expression, cancellationToken);
        var primaryError = ReadOptionalString(response, "primaryError");
        var restoreError = ReadOptionalString(response, "restoreError");
        if (!string.IsNullOrWhiteSpace(restoreError))
        {
            throw new InvalidOperationException("无法恢复任务原有归档状态：" + restoreError);
        }

        if (!string.IsNullOrWhiteSpace(primaryError))
        {
            throw new InvalidOperationException("Codex 桌面缓存刷新失败：" + primaryError);
        }

        var states = await InspectVisibleThreadsAsync(session, cancellationToken);
        return new DesktopRefreshResult
        {
            ModuleUrl = sender.ModuleUrl,
            SenderExport = sender.ExportName,
            OriginalArchived = originalArchived,
            FinalDesktopState = states.GetValueOrDefault(threadId)
        };
    }

    public async Task SetArchivedStateAsync(
        string threadId,
        bool archived,
        CancellationToken cancellationToken = default)
    {
        await using var session = await OpenSessionAsync(cancellationToken);
        var sender = await session.FindRequestSenderAsync(cancellationToken);
        var moduleUrl = JsonSerializer.Serialize(sender.ModuleUrl);
        var senderExport = JsonSerializer.Serialize(sender.ExportName);
        var serializedThreadId = JsonSerializer.Serialize(threadId);
        var archivedValue = archived ? "true" : "false";
        var expression = $$"""
            (async () => {
              const module = await import({{moduleUrl}});
              const send = module[{{senderExport}}];
              const threadId = {{serializedThreadId}};
              if ({{archivedValue}}) {
                await send("hydrate-background-threads", { hostId: "local", threadIds: [threadId] });
                await send("archive-conversation", {
                  hostId: "local",
                  conversationId: threadId,
                  source: "dynamic_tool",
                });
              } else {
                await send("unarchive-conversation", {
                  hostId: "local",
                  conversationId: threadId,
                  restorePinnedPosition: true,
                });
              }
              return true;
            })()
            """;
        await session.EvaluateAsync(expression, cancellationToken);
    }

    private static string? ReadOptionalString(JsonElement element, string propertyName)
    {
        return element.ValueKind == JsonValueKind.Object &&
               element.TryGetProperty(propertyName, out var value) &&
               value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static async Task<IReadOnlyDictionary<string, DesktopThreadState>> InspectVisibleThreadsAsync(
        CdpSession session,
        CancellationToken cancellationToken)
    {
        var response = await session.EvaluateAsync(
            """
            (() => Array.from(document.querySelectorAll("[data-app-action-sidebar-thread-id]")).map((row) => {
              const rawId = row.getAttribute("data-app-action-sidebar-thread-id") || "";
              const id = rawId.includes(":") ? rawId.slice(rawId.lastIndexOf(":") + 1) : rawId;
              const leadingSlot = row.querySelector(".flex.w-4.shrink-0.items-center.justify-center > *")
                || row.querySelector(".relative.flex.size-5, .relative.flex.items-center.justify-center");
              const hasCachedError = !!leadingSlot?.querySelector('[class*="text-token-error-foreground"]')
                || String(leadingSlot?.className || "").includes("text-token-error-foreground");
              const isRunning = !!leadingSlot?.querySelector(".animate-spin")
                || !!row.querySelector('[aria-label*="停止"], [aria-label*="Stop"]');
              const hasStatusIndicator = !!leadingSlot && leadingSlot.innerHTML.trim().length > 0;
              return {
                id,
                hostId: row.getAttribute("data-app-action-sidebar-thread-host-id") || "local",
                title: row.getAttribute("data-app-action-sidebar-thread-title")
                  || String(row.innerText || "").split("\n")[0].trim(),
                isVisible: true,
                isActive: row.getAttribute("data-app-action-sidebar-thread-active") === "true",
                isRunning,
                isBusy: isRunning || (hasStatusIndicator && !hasCachedError),
                hasCachedError,
              };
            }))()
            """,
            cancellationToken);
        var states = JsonSerializer.Deserialize<DesktopThreadState[]>(response.GetRawText(), JsonOptions) ?? [];
        return states
            .Where(state => !string.IsNullOrWhiteSpace(state.Id))
            .GroupBy(state => state.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
    }

    private static async Task<CdpSession> OpenSessionAsync(CancellationToken cancellationToken)
    {
        var ports = CodexProcessDetector.FindRemoteDebuggingPorts()
            .Concat([63920, 9222, 9223])
            .Distinct()
            .ToArray();

        Exception? lastError = null;
        foreach (var port in ports)
        {
            try
            {
                using var response = await HttpClient.GetAsync(
                    $"http://127.0.0.1:{port}/json/list",
                    cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    continue;
                }

                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
                foreach (var target in document.RootElement.EnumerateArray())
                {
                    var type = target.TryGetProperty("type", out var typeValue) ? typeValue.GetString() : null;
                    var url = target.TryGetProperty("url", out var urlValue) ? urlValue.GetString() : null;
                    var webSocketUrl = target.TryGetProperty("webSocketDebuggerUrl", out var socketValue)
                        ? socketValue.GetString()
                        : null;
                    if (type != "page" || url != "app://-/index.html" || string.IsNullOrWhiteSpace(webSocketUrl))
                    {
                        continue;
                    }

                    if (!Uri.TryCreate(webSocketUrl, UriKind.Absolute, out var socketUri) ||
                        socketUri.Scheme != "ws" ||
                        !string.Equals(socketUri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    return await CdpSession.ConnectAsync(socketUri, port, cancellationToken);
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                lastError = error;
            }
        }

        throw new InvalidOperationException(
            "未找到 Codex 桌面调试接口。请确认 Codex 正在运行，并由 Codex++ 启用了本机调试端口。",
            lastError);
    }

    private sealed record RequestSender(string ModuleUrl, string ExportName);

    private sealed class CdpSession : IAsyncDisposable
    {
        private readonly ClientWebSocket _socket;
        private readonly CancellationTokenSource _lifetime = new();
        private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private readonly TaskCompletionSource<ScriptInfo> _requestModule = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Task _receiveTask;
        private int _nextId;

        private CdpSession(ClientWebSocket socket)
        {
            _socket = socket;
            _receiveTask = ReceiveLoopAsync();
        }

        public static async Task<CdpSession> ConnectAsync(
            Uri socketUri,
            int debuggingPort,
            CancellationToken cancellationToken)
        {
            var socket = new ClientWebSocket();
            try
            {
                socket.Options.SetRequestHeader("Origin", $"http://127.0.0.1:{debuggingPort}");
            }
            catch
            {
            }

            await socket.ConnectAsync(socketUri, cancellationToken);
            return new CdpSession(socket);
        }

        public async Task<RequestSender> FindRequestSenderAsync(CancellationToken cancellationToken)
        {
            await SendCommandAsync("Debugger.enable", new { }, cancellationToken);
            var script = await _requestModule.Task.WaitAsync(TimeSpan.FromSeconds(3), cancellationToken);
            var sourceResult = await SendCommandAsync(
                "Debugger.getScriptSource",
                new { scriptId = script.ScriptId },
                cancellationToken);
            var source = sourceResult.GetProperty("scriptSource").GetString() ?? string.Empty;
            var functionMatch = Regex.Match(
                source,
                @"function\s+(?<name>[A-Za-z_$][A-Za-z0-9_$]*)\([^)]*\)\{return\s+[A-Za-z_$][A-Za-z0-9_$]*\.sendRequest\(",
                RegexOptions.CultureInvariant);
            if (!functionMatch.Success)
            {
                throw new InvalidDataException("无法识别当前 Codex 版本的请求发送函数。");
            }

            var internalName = functionMatch.Groups["name"].Value;
            var exportMatch = Regex.Match(
                source,
                $@"(?:^|,)\s*{Regex.Escape(internalName)}\s+as\s+(?<name>[A-Za-z_$][A-Za-z0-9_$]*)(?:,|$)",
                RegexOptions.CultureInvariant | RegexOptions.Multiline);
            if (!exportMatch.Success)
            {
                throw new InvalidDataException("无法识别当前 Codex 版本的请求模块导出。");
            }

            return new RequestSender(script.Url, exportMatch.Groups["name"].Value);
        }

        public async Task<JsonElement> EvaluateAsync(
            string expression,
            CancellationToken cancellationToken)
        {
            var response = await SendCommandAsync(
                "Runtime.evaluate",
                new
                {
                    expression,
                    awaitPromise = true,
                    returnByValue = true
                },
                cancellationToken,
                TimeSpan.FromSeconds(45));
            if (response.TryGetProperty("exceptionDetails", out var exceptionDetails))
            {
                throw new InvalidOperationException(
                    "Codex 页面脚本执行失败：" + exceptionDetails.GetRawText());
            }

            var remoteObject = response.GetProperty("result");
            return remoteObject.TryGetProperty("value", out var value)
                ? value.Clone()
                : JsonSerializer.SerializeToElement<object?>(null);
        }

        private async Task<JsonElement> SendCommandAsync(
            string method,
            object parameters,
            CancellationToken cancellationToken,
            TimeSpan? timeout = null)
        {
            var id = Interlocked.Increment(ref _nextId);
            var completion = new TaskCompletionSource<JsonElement>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_pending.TryAdd(id, completion))
            {
                throw new InvalidOperationException("无法登记 Codex 调试请求。");
            }

            var payload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                id,
                method,
                @params = parameters
            });
            await _sendLock.WaitAsync(cancellationToken);
            try
            {
                await _socket.SendAsync(
                    new ArraySegment<byte>(payload),
                    WebSocketMessageType.Text,
                    true,
                    cancellationToken);
            }
            finally
            {
                _sendLock.Release();
            }

            try
            {
                return await completion.Task.WaitAsync(timeout ?? TimeSpan.FromSeconds(10), cancellationToken);
            }
            finally
            {
                _pending.TryRemove(id, out _);
            }
        }

        private async Task ReceiveLoopAsync()
        {
            var buffer = new byte[64 * 1024];
            try
            {
                while (!_lifetime.IsCancellationRequested && _socket.State == WebSocketState.Open)
                {
                    using var message = new MemoryStream();
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await _socket.ReceiveAsync(
                            new ArraySegment<byte>(buffer),
                            _lifetime.Token);
                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            throw new WebSocketException("Codex 调试连接已关闭。");
                        }

                        message.Write(buffer, 0, result.Count);
                    }
                    while (!result.EndOfMessage);

                    using var document = JsonDocument.Parse(message.ToArray());
                    var root = document.RootElement;
                    if (root.TryGetProperty("id", out var idValue) && idValue.TryGetInt32(out var id))
                    {
                        if (!_pending.TryRemove(id, out var completion))
                        {
                            continue;
                        }

                        if (root.TryGetProperty("error", out var error))
                        {
                            completion.TrySetException(new InvalidOperationException(error.GetRawText()));
                        }
                        else
                        {
                            completion.TrySetResult(root.GetProperty("result").Clone());
                        }

                        continue;
                    }

                    if (root.TryGetProperty("method", out var method) &&
                        method.GetString() == "Debugger.scriptParsed" &&
                        root.TryGetProperty("params", out var eventParameters))
                    {
                        var url = eventParameters.TryGetProperty("url", out var urlValue)
                            ? urlValue.GetString() ?? string.Empty
                            : string.Empty;
                        if (url.Contains(RequestModuleMarker, StringComparison.Ordinal))
                        {
                            _requestModule.TrySetResult(new ScriptInfo(
                                eventParameters.GetProperty("scriptId").GetString() ?? string.Empty,
                                url));
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
            {
            }
            catch (Exception error)
            {
                _requestModule.TrySetException(error);
                foreach (var completion in _pending.Values)
                {
                    completion.TrySetException(error);
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            _lifetime.Cancel();
            try
            {
                if (_socket.State == WebSocketState.Open)
                {
                    await _socket.CloseOutputAsync(
                        WebSocketCloseStatus.NormalClosure,
                        "done",
                        CancellationToken.None);
                }
            }
            catch
            {
            }

            try
            {
                await _receiveTask;
            }
            catch
            {
            }

            _socket.Dispose();
            _sendLock.Dispose();
            _lifetime.Dispose();
        }

        private sealed record ScriptInfo(string ScriptId, string Url);
    }
}
