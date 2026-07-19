using CodexConversationRepairer;
using System.Text.Json;

if (args.Length == 2 && args[0] == "--inspect" && Guid.TryParse(args[1], out _))
{
    var inspectBridge = new CodexDesktopBridge();
    var state = await inspectBridge.InspectThreadAsync(args[1]);
    if (state is null)
    {
        Console.Error.WriteLine("LIVE_INSPECT_FAILED：任务当前不在可见侧栏中");
        return 1;
    }

    Console.WriteLine("LIVE_INSPECT_OK");
    Console.WriteLine(JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
    return 0;
}

if (args.Length != 1 || !Guid.TryParse(args[0], out _))
{
    Console.Error.WriteLine("用法：CodexConversationRepairer.LiveSmoke <任务ID> | --inspect <任务ID>");
    return 2;
}

var threadId = args[0];
var paths = AppPaths.Default;
var scanner = new CodexStateScanner(paths);
var thread = (await scanner.ScanAsync()).SingleOrDefault(item => item.Id == threadId);
if (thread is null)
{
    Console.Error.WriteLine("LIVE_SMOKE_FAILED：未找到任务");
    return 1;
}

var bridge = new CodexDesktopBridge();
var probe = await bridge.ProbeAsync();
var desktopState = await bridge.InspectThreadAsync(threadId);
Console.WriteLine("LIVE_PROBE_OK");
Console.WriteLine(desktopState is null ? "THREAD_NOT_VISIBLE" : JsonSerializer.Serialize(desktopState));
Console.WriteLine(probe.ModuleUrl);
return 0;
