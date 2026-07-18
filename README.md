# Codex 对话修复器

当前版本：`1.3.0`

这是一个面向 Windows Codex Desktop 的本地对话修复工具。它用于处理以下异常：

开源地址：[ANL-694/codex-conversation-repairer](https://github.com/ANL-694/codex-conversation-repairer)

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
- 免退出热修复只允许未打开、未运行、未加载中的任务。
- 在线模式使用 SQLite Online Backup 创建一致性数据库快照，再备份 WAL/SHM、全局状态和目标 JSONL。
- 缓存刷新调用 Codex 自身的 `archive-conversation` / `unarchive-conversation`，并恢复原归档状态。
- 退出后修复仍要求 Codex 完全退出，作为调试接口不可用时的保底模式。
- 不删除对话，不修改归档状态，不清空历史。
- 修复后执行 SQLite 完整性检查，并再次核对数据库和 JSONL 的 `cwd`。
- “管理历史备份”只列出 `C:\Users\24271\.codex\backups` 的直接子项。
- 原始对话 `sessions` 和归档对话 `archived_sessions` 只统计容量，绝不会进入删除列表。
- 清理操作再次校验路径边界并拒绝重解析点，确认后只移入 Windows 回收站，不做永久删除。

备份默认保存在：

`C:\Users\24271\.codex\backups\conversation-repair-时间-对话ID`

或：

`C:\Users\24271\.codex\backups\conversation-hot-repair-时间-对话ID`

手动备份保存在：

`C:\Users\24271\.codex\backups\conversation-manual-backup-时间-对话ID`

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
4. 如果只是缓存卡死、红色错误图标或无法发送，先在 Codex 中切换到其他任务，再点击“免退出热修复”。
5. 如果工作目录异常，检查自动建议的项目目录；热修复会同时更新数据库和 JSONL。
6. 若提示未找到桌面调试接口，则从系统托盘完全退出 Codex，再点击“退出后修复”。
7. 需要保留当前任务时，点击“备份所选对话”；备份过程不会修改或关闭对话。
8. 点击“管理历史备份”查看三类容量、打开备份，或把明确不再需要的历史备份移入回收站。

免退出模式依赖当前 Codex 进程开放本机 DevTools 调试端口。现有 Codex++ 安装会负责启动该端口；实际归档、取消归档和缓存刷新仍由 Codex 官方 App Server 执行。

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

指定一个已空闲的真实任务执行在线回归：

```powershell
dotnet run --project .\tests\CodexConversationRepairer.LiveSmoke\CodexConversationRepairer.LiveSmoke.csproj -c Release -- 任务ID
```
