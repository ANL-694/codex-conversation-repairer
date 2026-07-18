using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace CodexConversationRepairer;

public sealed class BackupManagerForm : Form
{
    private static readonly Color Accent = Color.FromArgb(0, 122, 112);
    private static readonly Color Danger = Color.FromArgb(185, 28, 28);
    private static readonly Color TextPrimary = Color.FromArgb(31, 41, 55);
    private static readonly Color TextSecondary = Color.FromArgb(75, 85, 99);
    private static readonly Color Surface = Color.White;
    private static readonly Color Canvas = Color.FromArgb(244, 246, 248);

    private readonly AppPaths _paths;
    private readonly ThreadRecord? _selectedThread;
    private readonly BackupCatalogService _catalogService;
    private readonly OnlineBackupService _backupService;
    private readonly BindingList<BackupCatalogItem> _items = [];
    private readonly DataGridView _grid = new();
    private readonly Label _sessionsSizeValue = new();
    private readonly Label _archivedSizeValue = new();
    private readonly Label _backupsSizeValue = new();
    private readonly Label _totalSizeValue = new();
    private readonly Label _selectionLabel = new();
    private readonly Label _statusLabel = new();
    private readonly ProgressBar _progressBar = new();
    private readonly Button _refreshButton = new();
    private readonly Button _openSelectedButton = new();
    private readonly Button _manualBackupButton = new();
    private readonly Button _deleteButton = new();

    public BackupManagerForm(AppPaths paths, ThreadRecord? selectedThread)
    {
        _paths = paths;
        _selectedThread = selectedThread;
        _catalogService = new BackupCatalogService(paths);
        _backupService = new OnlineBackupService(paths, new CodexStateStore(paths));
        ConfigureWindow();
        BuildLayout();
        Shown += async (_, _) => await RefreshAsync();
    }

    public string? LastCreatedBackupDirectory { get; private set; }

    private void ConfigureWindow()
    {
        Text = $"Codex 备份管理 {AppInfo.Version}";
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(900, 560);
        Size = new Size(1120, 700);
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
            RowCount = 5,
            Padding = new Padding(18),
            BackColor = Canvas
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 78));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        Controls.Add(root);

        root.Controls.Add(BuildHeader(), 0, 0);
        root.Controls.Add(BuildStorageOverview(), 0, 1);
        root.Controls.Add(BuildGridPanel(), 0, 2);
        root.Controls.Add(BuildActions(), 0, 3);
        root.Controls.Add(BuildStatusBar(), 0, 4);
    }

    private Control BuildHeader()
    {
        var panel = new Panel { Dock = DockStyle.Fill, BackColor = Canvas };
        var title = new Label
        {
            Text = "对话与历史备份",
            AutoSize = true,
            Font = new Font(Font.FontFamily, 17F, FontStyle.Bold),
            ForeColor = TextPrimary,
            Location = new Point(0, 2)
        };
        var subtitle = new Label
        {
            Text = "删除列表仅来自 .codex\\backups；原始对话和归档对话只统计容量，不会进入清理列表。",
            AutoSize = true,
            Font = new Font(Font.FontFamily, 9.5F),
            ForeColor = TextSecondary,
            Location = new Point(2, 39)
        };
        panel.Controls.Add(title);
        panel.Controls.Add(subtitle);
        return panel;
    }

    private Control BuildStorageOverview()
    {
        var panel = CreateSurfacePanel();
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 2,
            Padding = new Padding(14, 9, 14, 8)
        };
        for (var index = 0; index < 4; index++)
        {
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        }

        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        AddStorageColumn(layout, 0, "原始对话", _sessionsSizeValue);
        AddStorageColumn(layout, 1, "归档对话", _archivedSizeValue);
        AddStorageColumn(layout, 2, "真正备份", _backupsSizeValue);
        AddStorageColumn(layout, 3, "三类合计", _totalSizeValue);
        panel.Controls.Add(layout);
        return panel;
    }

    private void AddStorageColumn(
        TableLayoutPanel layout,
        int column,
        string labelText,
        Label valueLabel)
    {
        var label = new Label
        {
            Text = labelText,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = TextSecondary,
            Font = new Font(Font, FontStyle.Bold)
        };
        valueLabel.Text = "正在统计";
        valueLabel.Dock = DockStyle.Fill;
        valueLabel.TextAlign = ContentAlignment.MiddleCenter;
        valueLabel.ForeColor = TextPrimary;
        valueLabel.Font = new Font(Font.FontFamily, 12F, FontStyle.Bold);
        layout.Controls.Add(label, column, 0);
        layout.Controls.Add(valueLabel, column, 1);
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
        _grid.MultiSelect = true;
        _grid.ReadOnly = true;
        _grid.RowHeadersVisible = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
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
            HeaderText = "类型",
            DataPropertyName = nameof(BackupCatalogItem.KindLabel),
            Width = 125
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "备份名称",
            DataPropertyName = nameof(BackupCatalogItem.Name),
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            FillWeight = 180
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "关联对话",
            DataPropertyName = nameof(BackupCatalogItem.RelatedThread),
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            FillWeight = 150
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "大小",
            DataPropertyName = nameof(BackupCatalogItem.SizeDisplay),
            Width = 92
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "创建时间",
            DataPropertyName = nameof(BackupCatalogItem.CreatedDisplay),
            Width = 150
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "状态",
            DataPropertyName = nameof(BackupCatalogItem.StatusDisplay),
            Width = 90
        });
        _grid.DataSource = _items;
        _grid.SelectionChanged += (_, _) => UpdateSelectionState();
        _grid.CellDoubleClick += (_, eventArgs) =>
        {
            if (eventArgs.RowIndex >= 0)
            {
                OpenSelectedBackup();
            }
        };
        _grid.CellToolTipTextNeeded += GridOnCellToolTipTextNeeded;
        panel.Controls.Add(_grid);
        return panel;
    }

    private Control BuildActions()
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 6,
            Padding = new Padding(0, 10, 0, 0)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 98));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 132));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 108));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 148));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 126));

        _selectionLabel.Dock = DockStyle.Fill;
        _selectionLabel.TextAlign = ContentAlignment.MiddleLeft;
        _selectionLabel.ForeColor = TextSecondary;
        layout.Controls.Add(_selectionLabel, 0, 0);

        _refreshButton.Text = "刷新";
        ConfigureSecondaryButton(_refreshButton);
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        layout.Controls.Add(_refreshButton, 1, 0);

        var openRootButton = new Button { Text = "打开备份目录" };
        ConfigureSecondaryButton(openRootButton);
        openRootButton.Click += (_, _) => OpenPath(_paths.BackupsDirectory);
        layout.Controls.Add(openRootButton, 2, 0);

        _openSelectedButton.Text = "打开所选";
        ConfigureSecondaryButton(_openSelectedButton);
        _openSelectedButton.Click += (_, _) => OpenSelectedBackup();
        layout.Controls.Add(_openSelectedButton, 3, 0);

        _manualBackupButton.Text = "备份当前对话";
        ConfigurePrimaryButton(_manualBackupButton);
        _manualBackupButton.Enabled = _selectedThread is not null;
        _manualBackupButton.Click += async (_, _) => await CreateManualBackupAsync();
        layout.Controls.Add(_manualBackupButton, 4, 0);

        _deleteButton.Text = "移入回收站";
        ConfigureDangerButton(_deleteButton);
        _deleteButton.Click += async (_, _) => await DeleteSelectedAsync();
        layout.Controls.Add(_deleteButton, 5, 0);
        return layout;
    }

    private Control BuildStatusBar()
    {
        var panel = new Panel { Dock = DockStyle.Fill, BackColor = Canvas };
        _statusLabel.Text = "准备就绪";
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

    private async Task RefreshAsync()
    {
        SetBusy(true, "正在统计对话与备份容量...");
        try
        {
            var snapshot = await _catalogService.ScanAsync();
            _sessionsSizeValue.Text = ByteSizeFormatter.Format(snapshot.Storage.SessionsBytes);
            _archivedSizeValue.Text = ByteSizeFormatter.Format(snapshot.Storage.ArchivedSessionsBytes);
            _backupsSizeValue.Text = ByteSizeFormatter.Format(snapshot.Storage.BackupsBytes);
            _totalSizeValue.Text = ByteSizeFormatter.Format(snapshot.Storage.TotalBytes);

            _items.RaiseListChangedEvents = false;
            _items.Clear();
            foreach (var item in snapshot.Backups)
            {
                _items.Add(item);
            }

            _items.RaiseListChangedEvents = true;
            _items.ResetBindings();
            _statusLabel.Text = $"已列出 {_items.Count} 个备份项目；可清理容量 {ByteSizeFormatter.Format(snapshot.Storage.BackupsBytes)}";
        }
        catch (Exception error)
        {
            _statusLabel.Text = "备份扫描失败";
            MessageBox.Show(this, error.Message, "备份扫描失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetBusy(false);
            UpdateSelectionState();
        }
    }

    private async Task CreateManualBackupAsync()
    {
        if (_selectedThread is null)
        {
            return;
        }

        var blockingReason = ConversationBackupPolicy.GetBlockingReason(_selectedThread);
        if (blockingReason is not null)
        {
            MessageBox.Show(this, blockingReason, "请等待对话空闲", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var rolloutPath = PathUtilities.NormalizeDisplayPath(_selectedThread.RolloutPath);
        var sessionSize = File.Exists(rolloutPath)
            ? new FileInfo(rolloutPath).Length
            : 0;
        var confirm = MessageBox.Show(this,
            $"将备份当前选择的对话：\n\n{_selectedThread.DisplayTitle}\n{_selectedThread.Id}\n\n" +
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

        SetBusy(true, "正在创建并校验对话备份...");
        try
        {
            var result = await _backupService.CreateManualAsync(_selectedThread);
            LastCreatedBackupDirectory = result.Directory;
            await RefreshAsync();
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

    private async Task DeleteSelectedAsync()
    {
        var selected = SelectedItems;
        if (selected.Count == 0)
        {
            return;
        }

        var blocked = selected.Where(item => !item.IsDeletable).ToArray();
        if (blocked.Length > 0)
        {
            MessageBox.Show(this,
                "所选内容包含被安全保护禁止删除的项目，请取消选择后重试。\n\n" +
                string.Join("\n", blocked.Select(item => item.Name)),
                "无法清理",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        var totalBytes = selected.Sum(item => item.SizeBytes);
        var names = string.Join("\n", selected.Take(6).Select(item => $"• {item.Name}"));
        if (selected.Count > 6)
        {
            names += $"\n• 另有 {selected.Count - 6} 项";
        }

        var confirm = MessageBox.Show(this,
            $"将把 {selected.Count} 个备份项目移入 Windows 回收站，共 {ByteSizeFormatter.Format(totalBytes)}：\n\n{names}\n\n" +
            "只会处理 .codex\\backups 的直接子项。原始对话和归档对话不会被删除。是否继续？",
            "确认清理历史备份",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);
        if (confirm != DialogResult.Yes)
        {
            return;
        }

        SetBusy(true, "正在把所选备份移入回收站...");
        var deleted = new List<BackupCatalogItem>();
        var failures = new List<string>();
        try
        {
            foreach (var item in selected)
            {
                try
                {
                    await _catalogService.MoveToRecycleBinAsync(item.FullPath);
                    deleted.Add(item);
                }
                catch (Exception error)
                {
                    failures.Add($"{item.Name}：{error.Message}");
                }
            }

            await RefreshAsync();
            var message = $"已将 {deleted.Count} 个备份项目移入回收站。";
            if (failures.Count > 0)
            {
                message += "\n\n以下项目未处理：\n" + string.Join("\n", failures);
            }

            MessageBox.Show(this,
                message,
                failures.Count == 0 ? "清理完成" : "部分清理完成",
                MessageBoxButtons.OK,
                failures.Count == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private IReadOnlyList<BackupCatalogItem> SelectedItems => _grid.SelectedRows
        .Cast<DataGridViewRow>()
        .Select(row => row.DataBoundItem as BackupCatalogItem)
        .Where(item => item is not null)
        .Cast<BackupCatalogItem>()
        .DistinctBy(item => item.FullPath, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private void UpdateSelectionState()
    {
        var selected = SelectedItems;
        var selectedBytes = selected.Sum(item => item.SizeBytes);
        _selectionLabel.Text = selected.Count == 0
            ? _selectedThread is null
                ? "未选择备份；当前也没有可供手动备份的对话。"
                : $"当前对话：{_selectedThread.DisplayTitle}"
            : $"已选择 {selected.Count} 项，共 {ByteSizeFormatter.Format(selectedBytes)}";
        _openSelectedButton.Enabled = !_progressBar.Visible && selected.Count == 1;
        _deleteButton.Enabled = !_progressBar.Visible && selected.Count > 0;
    }

    private void OpenSelectedBackup()
    {
        var selected = SelectedItems;
        if (selected.Count == 1)
        {
            OpenPath(selected[0].FullPath);
        }
    }

    private static void OpenPath(string path)
    {
        if (Directory.Exists(path))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{path}\"",
                UseShellExecute = true
            });
            return;
        }

        if (File.Exists(path))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{path}\"",
                UseShellExecute = true
            });
        }
    }

    private void GridOnCellToolTipTextNeeded(
        object? sender,
        DataGridViewCellToolTipTextNeededEventArgs eventArgs)
    {
        if (eventArgs.RowIndex < 0 ||
            _grid.Rows[eventArgs.RowIndex].DataBoundItem is not BackupCatalogItem item)
        {
            return;
        }

        eventArgs.ToolTipText = string.IsNullOrWhiteSpace(item.Warning)
            ? item.FullPath
            : $"{item.FullPath}\n{item.Warning}";
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _progressBar.Visible = busy;
        _refreshButton.Enabled = !busy;
        _manualBackupButton.Enabled = !busy && _selectedThread is not null;
        _grid.Enabled = !busy;
        UseWaitCursor = busy;
        if (status is not null)
        {
            _statusLabel.Text = status;
        }

        UpdateSelectionState();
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

    private static void ConfigureDangerButton(Button button)
    {
        ConfigurePrimaryButton(button);
        button.BackColor = Danger;
    }
}
