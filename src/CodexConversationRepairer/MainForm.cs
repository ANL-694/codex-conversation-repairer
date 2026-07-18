using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace CodexConversationRepairer;

public sealed class MainForm : Form
{
    private static readonly Color Accent = Color.FromArgb(0, 122, 112);
    private static readonly Color ErrorColor = Color.FromArgb(185, 28, 28);
    private static readonly Color WarningColor = Color.FromArgb(180, 83, 9);
    private static readonly Color TextPrimary = Color.FromArgb(31, 41, 55);
    private static readonly Color TextSecondary = Color.FromArgb(75, 85, 99);
    private static readonly Color Surface = Color.White;
    private static readonly Color Canvas = Color.FromArgb(244, 246, 248);

    private readonly AppPaths _paths;
    private readonly CodexStateScanner _scanner;
    private readonly RepairService _repairService;
    private readonly CodexDesktopBridge _desktopBridge;
    private readonly HotRepairService _hotRepairService;
    private readonly OnlineBackupService _manualBackupService;
    private readonly BindingList<ThreadRecord> _visibleThreads = [];
    private IReadOnlyList<ThreadRecord> _allThreads = [];

    private readonly DataGridView _grid = new();
    private readonly TextBox _searchBox = new();
    private readonly CheckBox _onlyProblemsCheckBox = new();
    private readonly CheckBox _showSubtasksCheckBox = new();
    private readonly ComboBox _pathBox = new();
    private readonly Label _threadIdValue = new();
    private readonly Label _diagnosisValue = new();
    private readonly Label _rolloutValue = new();
    private readonly Label _sessionCwdValue = new();
    private readonly Label _statusLabel = new();
    private readonly ProgressBar _progressBar = new();
    private readonly Button _scanButton = new();
    private readonly Button _hotRepairButton = new();
    private readonly Button _repairButton = new();
    private readonly Button _requestCloseButton = new();
    private readonly Button _manualBackupButton = new();
    private readonly Button _backupManagerButton = new();
    private string _desktopStatus = "Codex 桌面缓存未连接";

    public MainForm(AppPaths paths)
    {
        _paths = paths;
        _scanner = new CodexStateScanner(paths);
        _repairService = new RepairService(paths);
        _desktopBridge = new CodexDesktopBridge();
        _hotRepairService = new HotRepairService(paths, _desktopBridge);
        _manualBackupService = new OnlineBackupService(paths, new CodexStateStore(paths));
        ConfigureWindow();
        BuildLayout();
        Shown += async (_, _) => await ScanAsync();
    }

    private void ConfigureWindow()
    {
        Text = $"Codex 对话修复器 {AppInfo.Version}";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(1160, 680);
        Size = new Size(1320, 820);
        BackColor = Canvas;
        Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
        Icon = SystemIcons.Shield;
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(18),
            BackColor = Canvas
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 78));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        Controls.Add(root);

        root.Controls.Add(BuildHeader(), 0, 0);
        root.Controls.Add(BuildToolbar(), 0, 1);
        root.Controls.Add(BuildMainArea(), 0, 2);
        root.Controls.Add(BuildStatusBar(), 0, 3);
    }

    private Control BuildHeader()
    {
        var panel = new Panel { Dock = DockStyle.Fill, BackColor = Canvas };
        var title = new Label
        {
            Text = $"Codex 对话修复器 {AppInfo.Version}",
            AutoSize = true,
            Font = new Font(Font.FontFamily, 18F, FontStyle.Bold),
            ForeColor = TextPrimary,
            Location = new Point(0, 4)
        };
        var subtitle = new Label
        {
            Text = "可免退出刷新任务缓存、修复工作目录，并手动备份所选对话或管理历史备份。",
            AutoSize = true,
            Font = new Font(Font.FontFamily, 9.5F),
            ForeColor = TextSecondary,
            Location = new Point(2, 43)
        };
        panel.Controls.Add(title);
        panel.Controls.Add(subtitle);
        return panel;
    }

    private Control BuildToolbar()
    {
        var panel = CreateSurfacePanel();
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 7,
            Padding = new Padding(10, 8, 10, 8)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 104));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
        panel.Controls.Add(layout);

        layout.Controls.Add(CreateLabel("搜索", ContentAlignment.MiddleLeft), 0, 0);
        _searchBox.Dock = DockStyle.Fill;
        _searchBox.PlaceholderText = "Codex 侧栏标题、原始标题、对话 ID、路径或诊断原因";
        _searchBox.TextChanged += (_, _) => ApplyFilter();
        layout.Controls.Add(_searchBox, 1, 0);

        _onlyProblemsCheckBox.Text = "仅显示异常";
        _onlyProblemsCheckBox.Checked = false;
        _onlyProblemsCheckBox.Dock = DockStyle.Fill;
        _onlyProblemsCheckBox.CheckedChanged += (_, _) => ApplyFilter();
        layout.Controls.Add(_onlyProblemsCheckBox, 2, 0);

        _showSubtasksCheckBox.Text = "显示子任务";
        _showSubtasksCheckBox.Checked = false;
        _showSubtasksCheckBox.Dock = DockStyle.Fill;
        _showSubtasksCheckBox.CheckedChanged += (_, _) => ApplyFilter();
        layout.Controls.Add(_showSubtasksCheckBox, 3, 0);

        _scanButton.Text = "重新扫描";
        ConfigureSecondaryButton(_scanButton);
        _scanButton.Click += async (_, _) => await ScanAsync();
        layout.Controls.Add(_scanButton, 4, 0);

        var openHomeButton = new Button { Text = "打开数据目录" };
        ConfigureSecondaryButton(openHomeButton);
        openHomeButton.Click += (_, _) => OpenDirectory(_paths.CodexHome);
        layout.Controls.Add(openHomeButton, 5, 0);

        var startCodexButton = new Button { Text = "启动 Codex" };
        ConfigureSecondaryButton(startCodexButton);
        startCodexButton.Click += (_, _) => StartCodex();
        layout.Controls.Add(startCodexButton, 6, 0);
        return panel;
    }

    private Control BuildMainArea()
    {
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            SplitterWidth = 8,
            BackColor = Canvas
        };
        split.Panel1.Padding = new Padding(0, 12, 0, 0);
        split.Panel2.Padding = new Padding(0, 0, 0, 0);
        split.Panel1.Controls.Add(BuildGridPanel());
        split.Panel2.Controls.Add(BuildDetailsPanel());
        split.HandleCreated += (_, _) => split.BeginInvoke(new Action(() =>
        {
            var availableHeight = split.ClientSize.Height - split.SplitterWidth;
            if (availableHeight < 440)
            {
                return;
            }

            var desiredDistance = Math.Clamp(availableHeight - 220, 240, availableHeight - 180);
            split.SplitterDistance = desiredDistance;
            split.Panel1MinSize = 240;
            split.Panel2MinSize = 180;
        }));
        return split;
    }

    private Control BuildGridPanel()
    {
        var panel = CreateSurfacePanel();
        panel.Padding = new Padding(1);
        _grid.Dock = DockStyle.Fill;
        _grid.BackgroundColor = Surface;
        _grid.BorderStyle = BorderStyle.None;
        _grid.AutoGenerateColumns = false;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.MultiSelect = false;
        _grid.ReadOnly = true;
        _grid.RowHeadersVisible = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
        _grid.RowTemplate.Height = 34;
        _grid.ColumnHeadersHeight = 38;
        _grid.EnableHeadersVisualStyles = false;
        _grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Color.FromArgb(241, 243, 245),
            ForeColor = TextPrimary,
            Font = new Font(Font, FontStyle.Bold),
            SelectionBackColor = Color.FromArgb(241, 243, 245)
        };
        _grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Surface,
            ForeColor = TextPrimary,
            SelectionBackColor = Color.FromArgb(218, 242, 238),
            SelectionForeColor = TextPrimary,
            Padding = new Padding(4, 0, 4, 0)
        };
        _grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(250, 251, 252);
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "状态",
            DataPropertyName = nameof(ThreadRecord.HealthLabel),
            Width = 76
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "类型",
            DataPropertyName = nameof(ThreadRecord.TaskKindLabel),
            Width = 72
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "对话标题",
            DataPropertyName = nameof(ThreadRecord.DisplayTitle),
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            FillWeight = 170
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "最近更新",
            DataPropertyName = nameof(ThreadRecord.UpdatedDisplay),
            Width = 150
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "当前工作目录",
            DataPropertyName = nameof(ThreadRecord.CurrentCwd),
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            FillWeight = 165
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "建议目录",
            DataPropertyName = nameof(ThreadRecord.SuggestedCwd),
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            FillWeight = 165
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "归档",
            DataPropertyName = nameof(ThreadRecord.ArchivedLabel),
            Width = 76
        });
        _grid.DataSource = _visibleThreads;
        _grid.SelectionChanged += (_, _) => UpdateSelectionDetails();
        _grid.CellFormatting += GridOnCellFormatting;
        panel.Controls.Add(_grid);
        return panel;
    }

    private Control BuildDetailsPanel()
    {
        var panel = CreateSurfacePanel();
        panel.Padding = new Padding(16, 12, 16, 12);
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 5,
            RowCount = 5
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 108));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 142));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 142));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.Controls.Add(layout);

        layout.Controls.Add(CreateLabel("对话 ID", ContentAlignment.MiddleLeft), 0, 0);
        ConfigureValueLabel(_threadIdValue);
        layout.Controls.Add(_threadIdValue, 1, 0);

        layout.Controls.Add(CreateLabel("修复目录", ContentAlignment.MiddleLeft), 0, 1);
        _pathBox.Dock = DockStyle.Fill;
        _pathBox.DropDownStyle = ComboBoxStyle.DropDown;
        _pathBox.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
        _pathBox.AutoCompleteSource = AutoCompleteSource.ListItems;
        layout.Controls.Add(_pathBox, 1, 1);
        var browseButton = new Button { Text = "选择目录" };
        ConfigureSecondaryButton(browseButton);
        browseButton.Click += (_, _) => BrowseForDirectory();
        layout.Controls.Add(browseButton, 2, 1);
        _hotRepairButton.Text = "免退出热修复";
        ConfigurePrimaryButton(_hotRepairButton);
        _hotRepairButton.Click += async (_, _) => await HotRepairSelectedAsync();
        layout.Controls.Add(_hotRepairButton, 3, 1);
        _repairButton.Text = "退出后修复";
        ConfigureSecondaryButton(_repairButton);
        _repairButton.Click += async (_, _) => await RepairSelectedAsync();
        layout.Controls.Add(_repairButton, 4, 1);

        layout.Controls.Add(CreateLabel("诊断", ContentAlignment.MiddleLeft), 0, 2);
        ConfigureValueLabel(_diagnosisValue);
        layout.SetColumnSpan(_diagnosisValue, 4);
        layout.Controls.Add(_diagnosisValue, 1, 2);

        layout.Controls.Add(CreateLabel("JSONL 目录", ContentAlignment.MiddleLeft), 0, 3);
        ConfigureValueLabel(_sessionCwdValue);
        layout.Controls.Add(_sessionCwdValue, 1, 3);
        _requestCloseButton.Text = "关闭 Codex";
        ConfigureSecondaryButton(_requestCloseButton);
        _requestCloseButton.Click += (_, _) => RequestCodexClose();
        layout.Controls.Add(_requestCloseButton, 2, 3);
        _manualBackupButton.Text = "备份所选对话";
        ConfigureSecondaryButton(_manualBackupButton);
        _manualBackupButton.Enabled = false;
        _manualBackupButton.Click += async (_, _) => await BackupSelectedAsync();
        layout.Controls.Add(_manualBackupButton, 3, 3);
        _backupManagerButton.Text = "管理历史备份";
        ConfigureSecondaryButton(_backupManagerButton);
        _backupManagerButton.Click += (_, _) => OpenBackupManager();
        layout.Controls.Add(_backupManagerButton, 4, 3);

        layout.Controls.Add(CreateLabel("会话文件", ContentAlignment.TopLeft), 0, 4);
        ConfigureValueLabel(_rolloutValue);
        _rolloutValue.AutoEllipsis = true;
        _rolloutValue.TextAlign = ContentAlignment.TopLeft;
        layout.SetColumnSpan(_rolloutValue, 4);
        layout.Controls.Add(_rolloutValue, 1, 4);
        return panel;
    }

    private Control BuildStatusBar()
    {
        var panel = new Panel { Dock = DockStyle.Fill, BackColor = Canvas };
        _statusLabel.Text = "准备就绪";
        _statusLabel.AutoSize = false;
        _statusLabel.Dock = DockStyle.Fill;
        _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
        _statusLabel.ForeColor = TextSecondary;
        _progressBar.Dock = DockStyle.Right;
        _progressBar.Width = 180;
        _progressBar.Style = ProgressBarStyle.Marquee;
        _progressBar.Visible = false;
        panel.Controls.Add(_statusLabel);
        panel.Controls.Add(_progressBar);
        return panel;
    }

    private async Task ScanAsync()
    {
        SetBusy(true, "正在扫描 Codex 对话状态...");
        try
        {
            _allThreads = await _scanner.ScanAsync();
            var desktopStatus = "Codex 桌面缓存未连接";
            try
            {
                var desktopStates = await _desktopBridge.InspectVisibleThreadsAsync();
                foreach (var thread in _allThreads)
                {
                    thread.DesktopState = desktopStates.GetValueOrDefault(thread.Id);
                }

                desktopStatus = $"已检查 {desktopStates.Count} 个可见任务的桌面缓存";
            }
            catch
            {
            }

            _desktopStatus = desktopStatus;
            ApplyFilter();
        }
        catch (Exception error)
        {
            _statusLabel.Text = "扫描失败";
            MessageBox.Show(this, error.Message, "扫描失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void ApplyFilter()
    {
        var query = _searchBox.Text.Trim();
        var selectedId = SelectedThread?.Id;
        var filtered = _allThreads.Where(item =>
            (_showSubtasksCheckBox.Checked || !item.IsSpawnChild) &&
            (!_onlyProblemsCheckBox.Checked || item.EffectiveHealth != ThreadHealth.Healthy) &&
            (query.Length == 0 || item.SearchText.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        _visibleThreads.RaiseListChangedEvents = false;
        _visibleThreads.Clear();
        foreach (var item in filtered)
        {
            _visibleThreads.Add(item);
        }

        _visibleThreads.RaiseListChangedEvents = true;
        _visibleThreads.ResetBindings();
        if (selectedId is not null)
        {
            SelectThread(selectedId);
        }
        else
        {
            var activeId = filtered.FirstOrDefault(item => item.DesktopState?.IsActive == true)?.Id;
            if (activeId is not null)
            {
                SelectThread(activeId);
            }
        }

        UpdateSelectionDetails();
        UpdateStatusSummary();
    }

    private void UpdateStatusSummary()
    {
        var errorCount = _allThreads.Count(item => item.EffectiveHealth == ThreadHealth.Error);
        var warningCount = _allThreads.Count(item => item.EffectiveHealth == ThreadHealth.Warning);
        var mainCount = _allThreads.Count(item => !item.IsSpawnChild);
        var subtaskCount = _allThreads.Count - mainCount;
        _statusLabel.Text = $"扫描完成：主对话 {mainCount} 个，子任务 {subtaskCount} 个，当前显示 {_visibleThreads.Count} 个；异常 {errorCount} 个，需检查 {warningCount} 个；{_desktopStatus}";
    }

    private ThreadRecord? SelectedThread => _grid.CurrentRow?.DataBoundItem as ThreadRecord;

    private void SelectThread(string threadId)
    {
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.DataBoundItem is ThreadRecord item && item.Id == threadId)
            {
                row.Selected = true;
                _grid.CurrentCell = row.Cells[0];
                break;
            }
        }
    }

    private void UpdateSelectionDetails()
    {
        var item = SelectedThread;
        if (item is null)
        {
            _threadIdValue.Text = "未选择";
            _diagnosisValue.Text = "请从上方列表选择一个对话。";
            _rolloutValue.Text = string.Empty;
            _sessionCwdValue.Text = string.Empty;
            _pathBox.Text = string.Empty;
            _hotRepairButton.Enabled = false;
            _repairButton.Enabled = false;
            _manualBackupButton.Enabled = false;
            return;
        }

        _threadIdValue.Text = item.Id;
        _diagnosisValue.Text = item.DisplayDiagnosis;
        _diagnosisValue.ForeColor = item.EffectiveHealth switch
        {
            ThreadHealth.Error => ErrorColor,
            ThreadHealth.Warning => WarningColor,
            _ => TextSecondary
        };
        _rolloutValue.Text = item.RolloutPath;
        _sessionCwdValue.Text = item.SessionCwd ?? "尚未读取或不存在";
        _pathBox.Items.Clear();
        foreach (var path in new[] { item.SuggestedCwd, PathUtilities.NormalizeDisplayPath(item.CurrentCwd), item.SessionCwd }
                     .Where(path => PathUtilities.IsAbsoluteWindowsPath(path))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            _pathBox.Items.Add(path!);
        }

        _pathBox.Text = !string.IsNullOrWhiteSpace(item.SuggestedCwd)
            ? item.SuggestedCwd
            : PathUtilities.NormalizeDisplayPath(item.CurrentCwd);
        _hotRepairButton.Enabled = true;
        _repairButton.Enabled = item.Health != ThreadHealth.Healthy;
        _manualBackupButton.Enabled = true;
    }

    private async Task HotRepairSelectedAsync()
    {
        var item = SelectedThread;
        if (item is null)
        {
            return;
        }

        var repairMetadata = item.Health != ThreadHealth.Healthy;
        var targetPath = _pathBox.Text.Trim();
        if (repairMetadata &&
            (!PathUtilities.IsAbsoluteWindowsPath(targetPath) ||
             !Directory.Exists(PathUtilities.NormalizeDisplayPath(targetPath))))
        {
            MessageBox.Show(this, "请选择一个真实存在的绝对项目目录。", "目录无效", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var operationDescription = repairMetadata
            ? $"修复数据库与 JSONL 的工作目录，并刷新桌面缓存。\n\n原目录：{item.CurrentCwd}\n新目录：{targetPath}"
            : "工作目录元数据正常，本次只刷新该任务的 Codex 桌面缓存。";
        var confirm = MessageBox.Show(this,
            $"将免退出热修复以下任务：\n\n{item.Title}\n{item.Id}\n\n" +
            operationDescription + "\n\n" +
            "操作前会创建 SQLite 在线一致性备份，并备份 WAL/SHM、全局状态和会话 JSONL。\n" +
            "任务必须未打开、未运行，最终归档状态保持不变。是否继续？",
            "确认免退出热修复",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);
        if (confirm != DialogResult.Yes)
        {
            return;
        }

        SetBusy(true, "正在创建在线备份并热修复所选任务...");
        try
        {
            var result = await _hotRepairService.RepairAsync(
                item,
                targetPath,
                repairMetadata);
            var modeText = result.Mode == HotRepairMode.MetadataAndCache
                ? "目录元数据与桌面缓存"
                : "桌面缓存";
            MessageBox.Show(this,
                $"免退出热修复完成。\n\n修复内容：{modeText}\n" +
                $"最终归档状态：{(result.Archived ? "已归档" : "未归档")}\n" +
                $"数据库校验：{result.IntegrityResult}\n备份：{result.BackupDirectory}",
                "热修复成功",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            await ScanAsync();
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.Message, "热修复失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task RepairSelectedAsync()
    {
        var item = SelectedThread;
        if (item is null)
        {
            return;
        }

        var targetPath = _pathBox.Text.Trim();
        if (!PathUtilities.IsAbsoluteWindowsPath(targetPath) || !Directory.Exists(PathUtilities.NormalizeDisplayPath(targetPath)))
        {
            MessageBox.Show(this, "请选择一个真实存在的绝对项目目录。", "目录无效", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var running = CodexProcessDetector.FindRunningProcesses();
        if (running.Count > 0)
        {
            MessageBox.Show(this,
                "Codex 仍在运行，当前不会写入任何数据。\n\n" +
                "请从系统托盘完全退出 Codex。修复器会继续保持打开，退出后再次点击“备份并修复”。\n\n" +
                string.Join("\n", running.Select(process => $"{process.Name} (PID {process.Id})")),
                "请先退出 Codex",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        var confirm = MessageBox.Show(this,
            $"将修复以下对话：\n\n{item.Title}\n{item.Id}\n\n" +
            $"原目录：{item.CurrentCwd}\n新目录：{targetPath}\n\n" +
            "操作前会完整备份数据库、WAL/SHM、全局项目状态和会话 JSONL。是否继续？",
            "确认修复",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);
        if (confirm != DialogResult.Yes)
        {
            return;
        }

        SetBusy(true, "正在创建备份并修复所选对话...");
        try
        {
            var result = await _repairService.RepairAsync(item, targetPath);
            MessageBox.Show(this,
                $"对话修复完成。\n\n新目录：{result.NewCwd}\n数据库校验：{result.IntegrityResult}\n备份：{result.BackupDirectory}\n\n现在可以重新启动 Codex。",
                "修复成功",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            await ScanAsync();
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.Message, "修复失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task BackupSelectedAsync()
    {
        var item = SelectedThread;
        if (item is null)
        {
            return;
        }

        var blockingReason = ConversationBackupPolicy.GetBlockingReason(item);
        if (blockingReason is not null)
        {
            MessageBox.Show(this, blockingReason, "请等待对话空闲", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var rolloutPath = PathUtilities.NormalizeDisplayPath(item.RolloutPath);
        var sessionSize = File.Exists(rolloutPath)
            ? new FileInfo(rolloutPath).Length
            : 0;
        var confirm = MessageBox.Show(this,
            $"将备份以下对话：\n\n{item.DisplayTitle}\n{item.Id}\n\n" +
            $"会话文件约 {ByteSizeFormatter.Format(sessionSize)}。备份还包含一致性数据库快照、全局状态和校验清单。\n\n" +
            "创建备份不会修改、归档或关闭该对话。是否继续？",
            "确认备份对话",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2);
        if (confirm != DialogResult.Yes)
        {
            return;
        }

        SetBusy(true, "正在创建并校验所选对话备份...");
        try
        {
            var result = await _manualBackupService.CreateManualAsync(item);
            MessageBox.Show(this,
                $"对话备份完成。\n\n会话数据：{ByteSizeFormatter.Format(result.SessionBytes)}\n" +
                $"数据库校验：{result.IntegrityResult}\nSHA-256：{result.SessionSha256}\n\n{result.Directory}",
                "备份完成",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.Message, "备份失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void OpenBackupManager()
    {
        using var form = new BackupManagerForm(_paths, SelectedThread);
        form.ShowDialog(this);
    }

    private void BrowseForDirectory()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "选择该对话应使用的真实项目目录",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false,
            InitialDirectory = Directory.Exists(_pathBox.Text) ? _pathBox.Text : string.Empty
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _pathBox.Text = dialog.SelectedPath;
        }
    }

    private void RequestCodexClose()
    {
        var count = CodexProcessDetector.RequestGracefulClose();
        MessageBox.Show(this,
            count > 0
                ? "已向 Codex 主窗口发送关闭请求。若它仍留在系统托盘，请右键托盘图标并选择退出。"
                : "未找到可关闭的 Codex 主窗口。请检查系统托盘中是否仍有 Codex。",
            "关闭请求",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }

    private void StartCodex()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = "shell:AppsFolder\\OpenAI.Codex_2p2nqsd0c76g0!App",
                UseShellExecute = true
            });
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.Message, "启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static void OpenDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{path}\"",
            UseShellExecute = true
        });
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _progressBar.Visible = busy;
        _scanButton.Enabled = !busy;
        _hotRepairButton.Enabled = !busy && SelectedThread is not null;
        _repairButton.Enabled = !busy && SelectedThread?.Health != ThreadHealth.Healthy;
        _manualBackupButton.Enabled = !busy && SelectedThread is not null;
        _backupManagerButton.Enabled = !busy;
        _requestCloseButton.Enabled = !busy;
        UseWaitCursor = busy;
        if (status is not null)
        {
            _statusLabel.Text = status;
        }
    }

    private void GridOnCellFormatting(object? sender, DataGridViewCellFormattingEventArgs eventArgs)
    {
        if (eventArgs.RowIndex < 0 || _grid.Rows[eventArgs.RowIndex].DataBoundItem is not ThreadRecord item)
        {
            return;
        }

        if (_grid.Columns[eventArgs.ColumnIndex].DataPropertyName == nameof(ThreadRecord.HealthLabel))
        {
            var style = eventArgs.CellStyle ?? new DataGridViewCellStyle();
            style.ForeColor = item.EffectiveHealth switch
            {
                ThreadHealth.Error => ErrorColor,
                ThreadHealth.Warning => WarningColor,
                _ => Accent
            };
            style.Font = new Font(Font, FontStyle.Bold);
            eventArgs.CellStyle = style;
        }
    }

    private Panel CreateSurfacePanel()
    {
        var panel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Surface,
            Margin = new Padding(0)
        };
        panel.Paint += (_, eventArgs) =>
        {
            using var pen = new Pen(Color.FromArgb(220, 224, 229));
            eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            eventArgs.Graphics.DrawRectangle(pen, 0, 0, panel.Width - 1, panel.Height - 1);
        };
        return panel;
    }

    private Label CreateLabel(string text, ContentAlignment alignment)
    {
        return new Label
        {
            Text = text,
            Dock = DockStyle.Fill,
            TextAlign = alignment,
            ForeColor = TextSecondary,
            Font = new Font(Font, FontStyle.Bold)
        };
    }

    private void ConfigureValueLabel(Label label)
    {
        label.Dock = DockStyle.Fill;
        label.TextAlign = ContentAlignment.MiddleLeft;
        label.ForeColor = TextPrimary;
        label.AutoEllipsis = true;
    }

    private static void ConfigureSecondaryButton(Button button)
    {
        button.Dock = DockStyle.Fill;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderColor = Color.FromArgb(190, 197, 205);
        button.BackColor = Color.White;
        button.ForeColor = TextPrimary;
        button.Margin = new Padding(4, 0, 0, 0);
        button.Cursor = Cursors.Hand;
    }

    private static void ConfigurePrimaryButton(Button button)
    {
        button.Dock = DockStyle.Fill;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.BackColor = Accent;
        button.ForeColor = Color.White;
        button.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
        button.Margin = new Padding(4, 0, 0, 0);
        button.Cursor = Cursors.Hand;
    }
}
