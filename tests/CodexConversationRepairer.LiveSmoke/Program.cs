using CodexConversationRepairer;

if (args.Length != 1 || !Guid.TryParse(args[0], out _))
{
    Console.Error.WriteLine("用法：CodexConversationRepairer.LiveSmoke <任务ID>");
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

var stateStore = new CodexStateStore(paths);
var before = stateStore.ReadThread(threadId);
var bridge = new CodexDesktopBridge();
var probe = await bridge.ProbeAsync();
if (!before.Archived)
{
    var desktopState = await bridge.InspectThreadAsync(threadId);
    if (desktopState is null || desktopState.IsActive || desktopState.IsBusy || desktopState.IsRunning)
    {
        Console.WriteLine("LIVE_PROBE_OK");
        Console.WriteLine("LIVE_MUTATION_SKIPPED_UNSAFE");
        Console.WriteLine(probe.ModuleUrl);
        Console.WriteLine(probe.SenderExport);
        return 0;
    }
}

var repairService = new HotRepairService(paths, bridge);
var result = await repairService.RepairAsync(
    thread,
    PathUtilities.NormalizeDisplayPath(before.Cwd),
    repairMetadata: false);
var after = stateStore.ReadThread(threadId);
if (after.Archived != before.Archived || !PathUtilities.PathsEqual(after.Cwd, before.Cwd))
{
    Console.Error.WriteLine("LIVE_SMOKE_FAILED：最终状态与修复前不一致");
    return 1;
}

Console.WriteLine("LIVE_SMOKE_OK");
Console.WriteLine(result.BackupDirectory);
Console.WriteLine(probe.ModuleUrl);
return 0;
