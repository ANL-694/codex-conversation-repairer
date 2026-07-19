# Codex 对话修复器

当前版本：`1.3.2`

这是一个面向 Windows Codex Desktop 的本地对话修复工具。它用于处理以下异常：

开源地址：[ANL-694/codex-conversation-repairer](https://github.com/ANL-694/codex-conversation-repairer)

`1.3.2` 停用了存在递归归档风险的免退出热修复，并增加事故恢复模式。恢复模式会等待 ChatGPT 完全退出，只还原事故前备份与当前状态之间被错误归档的后代任务，不整库覆盖，也不回滚事故后其他任务的正常更新。

已在 ChatGPT Desktop `26.715.4045.0` 上完成只读桌面状态探测和真实事故恢复验证。

`1.3.1` 加入了新版 ChatGPT 右侧状态图标检测，但它使用的高层 `archive-conversation` 会递归归档父任务的后代任务，因此该版本已撤回并禁止继续使用。

- `Error submitting message`
- `failed to start turn: internal error; agent loop died unexpectedly`
- 任务元数据正常，但桌面缓存持续显示红色错误图标或无法继续发送
- 对话工作目录被写成项目 UUID
- 工作目录被解析到 `WindowsApps\...\app\项目ID`
- `state_5.sqlite` 与会话 JSONL 的 `cwd` 不一致
- 对话指向已经不存在的工作目录
- 数据库里大量代理子任务淹没主对话，导致用户找不到侧栏中的任务
- Codex 侧栏标题与数据库原始标题不同，按侧栏名称搜索不到
- 需要单独备份某个对话，并查看备份文件大小与 SHA-256
- 需要区分原始对话、归档对话和真正备份，安全清理历史备份

## 安全边界

- 默认只扫描，不自动写入；可同时识别可见任务的桌面缓存错误状态。
- 必须手动选择一个对话和真实项目目录。
- 免退出热修复已在界面和底层服务中同时停用，不再调用任何归档接口刷新缓存。
- 在线备份仍使用 SQLite Online Backup 创建一致性数据库快照，再备份 WAL/SHM、全局状态和目标 JSONL。
- 退出后修复仍要求 Codex 完全退出，作为调试接口不可用时的保底模式。
- 常规扫描、备份和目录修复不修改归档状态；事故恢复模式只还原备份已证明被错误改变的记录。
- 修复后执行 SQLite 完整性检查，并再次核对数据库和 JSONL 的 `cwd`。
- “管理历史备份”只列出 `%USERPROFILE%\.codex\backups` 的直接子项。
- 原始对话 `sessions` 和归档对话 `archived_sessions` 只统计容量，绝不会进入删除列表。
- 清理操作再次校验路径边界并拒绝重解析点，确认后只移入 Windows 回收站，不做永久删除。

备份默认保存在：

`%USERPROFILE%\.codex\backups\conversation-repair-时间-对话ID`

手动备份保存在：

`%USERPROFILE%\.codex\backups\conversation-manual-backup-时间-对话ID`

每个新版备份都包含 `backup.json`，记录对话标题、对话 ID、原始路径、会话大小、SHA-256、数据库校验结果、创建时间和工具版本。

## 容量说明

软件会把 Codex 数据分成三类显示：

- `sessions`：正在使用的原始对话历史。删除会导致任务历史丢失，工具不提供删除入口。
- `archived_sessions`：已归档但仍可打开的对话历史。删除同样会导致历史丢失，工具不提供删除入口。
- `backups`：修复前快照、手动对话备份和旧版程序等历史备份。只有这一类会出现在清理列表中。

因此，系统里看到的数 GB Codex 数据通常并不全是“备份”。应在“管理历史备份”中按类型、大小和关联对话逐项判断，不要直接删除 `sessions` 或 `archived_sessions`。

## 使用流程

1. 打开 `Codex对话修复器.exe`。
2. 列表默认只显示主对话；需要检查代理线程时再勾选“显示子任务”。
3. 可直接搜索 Codex 侧栏标题、原始标题、对话 ID 或工作目录；Codex 正在运行时优先显示侧栏标题。
4. 如果出现缓存卡死、红色错误图标或无法发送，先点击“备份所选对话”。
5. 如果工作目录异常，检查自动建议的项目目录，从系统托盘完全退出 ChatGPT，再点击“退出后修复”。
6. 不要使用 `1.3.1` 的“免退出热修复”；该入口在 `1.3.2` 中始终禁用。
7. 需要保留当前任务时，点击“备份所选对话”；备份过程不会修改或关闭对话。
8. 点击“管理历史备份”查看三类容量、打开备份，或把明确不再需要的历史备份移入回收站。

事故恢复模式仅用于有明确事故前备份的情况。它会逐项校验任务 ID、源文件、目标目录和 SQLite 记录，遇到额外差异会拒绝自动处理。

```powershell
.\Codex对话修复器.exe `
  --restore-incident "$env:USERPROFILE\.codex\backups\事故前备份目录" `
  --root-thread "根任务ID"
```

## 源码与测试

- 主程序：`src\CodexConversationRepairer`
- 烟雾测试：`tests\CodexConversationRepairer.Smoke`

构建：

```powershell
dotnet publish .\src\CodexConversationRepairer\CodexConversationRepairer.csproj -c Release -r win-x64 --self-contained true
```

测试：

```powershell
dotnet run --project .\tests\CodexConversationRepairer.Smoke\CodexConversationRepairer.Smoke.csproj -c Release
```

只读探测一个真实任务与桌面桥接：

```powershell
dotnet run --project .\tests\CodexConversationRepairer.LiveSmoke\CodexConversationRepairer.LiveSmoke.csproj -c Release -- 任务ID
```

只读检查一个可见任务的桌面状态：

```powershell
dotnet run --project .\tests\CodexConversationRepairer.LiveSmoke\CodexConversationRepairer.LiveSmoke.csproj -c Release -- --inspect 任务ID
```
