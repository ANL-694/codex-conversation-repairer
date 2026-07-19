using System.Diagnostics;

namespace CodexConversationRepairer;

public sealed class IncidentRecoveryForm : Form
{
    private readonly IncidentRecoveryService _service;
    private readonly IncidentRecoveryOptions _options;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Label _statusLabel = new();
    private readonly Label _detailLabel = new();
    private readonly ProgressBar _progressBar = new();
    private readonly Button _closeButton = new();
    private bool _operationStarted;
    private bool _operationFinished;

    public IncidentRecoveryForm(AppPaths paths, IncidentRecoveryOptions options)
    {
        _service = new IncidentRecoveryService(paths);
        _options = options;
        ConfigureWindow();
        BuildLayout();
        Shown += async (_, _) => await RunAsync();
        FormClosing += OnFormClosing;
    }

    private void ConfigureWindow()
    {
        Text = $"Codex 对话状态恢复 {AppInfo.Version}";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(660, 250);
        MinimumSize = new Size(660, 250);
        MaximumSize = new Size(860, 320);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = true;
    }

    private void BuildLayout()
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(24),
            ColumnCount = 1,
            RowCount = 5
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));

        _statusLabel.Dock = DockStyle.Fill;
        _statusLabel.Font = new Font(Font, FontStyle.Bold);
        _statusLabel.Text = "正在核对事故前备份...";
        layout.Controls.Add(_statusLabel, 0, 0);

        _detailLabel.Dock = DockStyle.Fill;
        _detailLabel.AutoEllipsis = true;
        _detailLabel.Text = _options.RootThreadId;
        layout.Controls.Add(_detailLabel, 0, 1);

        _progressBar.Dock = DockStyle.Fill;
        _progressBar.Style = ProgressBarStyle.Marquee;
        _progressBar.MarqueeAnimationSpeed = 24;
        layout.Controls.Add(_progressBar, 0, 2);

        _closeButton.Text = "取消";
        _closeButton.Anchor = AnchorStyles.Right;
        _closeButton.AutoSize = true;
        _closeButton.Click += (_, _) => Close();
        layout.Controls.Add(_closeButton, 0, 4);
        Controls.Add(layout);
    }

    private async Task RunAsync()
    {
        try
        {
            var plan = await Task.Run(
                () => _service.Analyze(_options.BackupDirectory, _options.RootThreadId),
                _lifetime.Token);
            if (plan.Candidates.Count == 0)
            {
                SetSuccess("状态已经恢复，无需再次处理。", "没有发现待恢复的错误归档记录。" );
                return;
            }

            _detailLabel.Text =
                $"已确认 {plan.DescendantCount} 个后代任务，其中 {plan.Candidates.Count} 个需要恢复。" +
                "请从系统托盘正常退出 ChatGPT，恢复器会在进程完全结束后自动处理。";

            var zeroChecks = 0;
            while (zeroChecks < 3)
            {
                _lifetime.Token.ThrowIfCancellationRequested();
                var running = CodexProcessDetector.FindRunningProcesses();
                if (running.Count == 0)
                {
                    zeroChecks++;
                    _statusLabel.Text = "正在确认 ChatGPT 已完全退出...";
                }
                else
                {
                    zeroChecks = 0;
                    _statusLabel.Text = $"等待 ChatGPT 退出，当前仍有 {running.Count} 个相关进程...";
                }

                await Task.Delay(1000, _lifetime.Token);
            }

            _operationStarted = true;
            _closeButton.Enabled = false;
            _statusLabel.Text = "正在恢复子任务文件与数据库状态，请勿启动 ChatGPT...";
            var result = await Task.Run(
                () => _service.Restore(_options.BackupDirectory, _options.RootThreadId),
                _lifetime.Token);
            _operationFinished = true;

            if (_options.RestartChatGpt)
            {
                _statusLabel.Text = "恢复完成，正在重新启动 ChatGPT...";
                await Task.Delay(800);
                StartChatGpt();
            }

            SetSuccess(
                $"恢复完成：{result.RestoredCount} 个子任务已回到原位置。",
                $"SQLite 完整性：{result.IntegrityResult}\n恢复前备份：{result.RecoveryBackupDirectory}" );
        }
        catch (OperationCanceledException)
        {
            _operationFinished = true;
        }
        catch (Exception error)
        {
            _operationFinished = true;
            _progressBar.Style = ProgressBarStyle.Blocks;
            _progressBar.Value = 0;
            _statusLabel.ForeColor = Color.Firebrick;
            _statusLabel.Text = "恢复失败，未完成的事务已尝试回滚。";
            _detailLabel.Text = error.Message;
            _closeButton.Text = "关闭";
            _closeButton.Enabled = true;
            MessageBox.Show(this, error.ToString(), "恢复失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void SetSuccess(string status, string detail)
    {
        _operationFinished = true;
        _progressBar.Style = ProgressBarStyle.Blocks;
        _progressBar.Value = 100;
        _statusLabel.ForeColor = Color.DarkGreen;
        _statusLabel.Text = status;
        _detailLabel.Text = detail;
        _closeButton.Text = "完成";
        _closeButton.Enabled = true;
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs eventArgs)
    {
        if (_operationStarted && !_operationFinished)
        {
            eventArgs.Cancel = true;
            return;
        }

        _lifetime.Cancel();
    }

    private static void StartChatGpt()
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = "shell:AppsFolder\\OpenAI.Codex_2p2nqsd0c76g0!App",
            UseShellExecute = true
        });
    }
}
