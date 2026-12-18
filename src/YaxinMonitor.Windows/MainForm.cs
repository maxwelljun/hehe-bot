using System.Diagnostics;
using YaxinMonitor.Core;

namespace YaxinMonitor.Windows;

internal sealed class MainForm : Form
{
    private readonly StateStore _store;
    private readonly MonitorService _service;
    private readonly LicenseClient _license;
    private readonly ComboBox _mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 105 };
    private readonly (StrategyPattern Pattern, CheckBox Box)[] _patterns =
    [
        (StrategyPattern.Streak, new() { Text = "连续同色", AutoSize = true }),
        (StrategyPattern.SingleAlternation, new() { Text = "单跳", AutoSize = true }),
        (StrategyPattern.DoubleAlternation, new() { Text = "二排", AutoSize = true }),
        (StrategyPattern.TripleAlternation, new() { Text = "三排", AutoSize = true }),
        (StrategyPattern.OneTwoAlternation, new() { Text = "一拖二", AutoSize = true }),
        (StrategyPattern.OneThreeAlternation, new() { Text = "一拖三", AutoSize = true }),
        (StrategyPattern.PlayerRuns, new() { Text = "四连闲", AutoSize = true })
    ];
    private readonly ComboBox _triggerSide = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100 };
    private readonly NumericUpDown _streakLength = NumberBox(20);
    private readonly ComboBox _direction = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100 };
    private readonly TextBox _stakes = new() { Width = 150 };
    private readonly TextBox _playerRunStakes = new() { Width = 150 };
    private readonly NumericUpDown _dailyLimit = NumberBox(1_000_000);
    private readonly NumericUpDown _reservedLimit = NumberBox(1_000_000);
    private readonly NumericUpDown _minimumSeconds = NumberBox(60);
    private readonly CheckBox _playSound = new() { Text = "下注及结算语音提醒", AutoSize = true };
    private readonly Button _start = new() { Text = "启动监控", AutoSize = true };
    private readonly Button _forceStart = new() { Text = "重置状态并启动", AutoSize = true };
    private readonly Button _stop = new() { Text = "停止监控", AutoSize = true, Enabled = false };
    private readonly Button _pause = new() { Text = "恢复自动下单", AutoSize = true, Enabled = false };
    private readonly Button _save = new() { Text = "保存设置", AutoSize = true };
    private readonly Button _reconcile = new() { Text = "订单对账", AutoSize = true };
    private readonly Button _update = new() { Text = "检查更新", AutoSize = true, Margin = new Padding(8, 0, 0, 0) };
    private readonly Button _rollback = new() { Text = "回滚版本", AutoSize = true };
    private readonly AppUpdater _updater;
    private UpdateInfo? _availableUpdate;
    private bool _updating;
    private readonly Label _connection = new() { AutoSize = true, Text = "未连接", Font = new Font(SystemFonts.MessageBoxFont!, FontStyle.Bold) };
    private readonly Label _summary = new() { AutoSize = true, Text = "桌台 0 · 余额 0 · 本地今日 0 · 在途 0" };
    private readonly Label _turnover = new() { AutoSize = true, Margin = new Padding(3, 6, 3, 0), Text = "网站码量  等待网站数据..." };
    private readonly DataGridView _tables = new();
    private readonly TextBox _log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
    private readonly ToolTip _toolTips = new();
    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _trayOrders;
    private YaxinSettings _currentSettings;
    private bool _exiting;

    public MainForm(StateStore store, YaxinSettings settings, LicenseClient license)
    {
        _store = store;
        _currentSettings = settings;
        _license = license;
        _updater = new AppUpdater(license, store.DirectoryPath, typeof(MainForm).Assembly.GetName().Version?.ToString(3) ?? "0.0.0");
        _service = new MonitorService(store, settings);
        _service.LogReceived += message => Ui(() => AddLog(message));
        _service.StatusChanged += message => Ui(() => _connection.Text = message);
        _service.SnapshotChanged += snapshot => Ui(() => ApplySnapshot(snapshot));

        Text = $"亚信全桌监控 v{_updater.CurrentVersion}";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(960, 640);
        Size = new Size(1180, 760);
        Font = SystemFonts.MessageBoxFont;

        _mode.Items.AddRange(Enum.GetValues<MonitorMode>().Cast<object>().ToArray());
        _mode.Format += (_, args) => args.Value = args.ListItem switch
        {
            MonitorMode.ReadOnly => "只读",
            MonitorMode.Simulation => "模拟",
            MonitorMode.Live => "真实",
            _ => args.ListItem?.ToString()
        };
        foreach (var (_, box) in _patterns) box.Margin = new Padding(6, 5, 0, 0);
        _triggerSide.Items.AddRange(Enum.GetValues<StrategyTriggerSide>().Cast<object>().ToArray());
        _triggerSide.Format += (_, args) => args.Value = args.ListItem switch
        {
            StrategyTriggerSide.Both => "庄和闲",
            StrategyTriggerSide.BankerOnly => "仅庄",
            StrategyTriggerSide.PlayerOnly => "仅闲",
            _ => args.ListItem?.ToString()
        };
        _streakLength.Minimum = 2;
        _direction.Items.AddRange(Enum.GetValues<StrategyDirection>().Cast<object>().ToArray());
        _direction.Format += (_, args) => args.Value = args.ListItem switch
        {
            StrategyDirection.Opposite => "反向",
            StrategyDirection.Follow => "顺向",
            _ => args.ListItem?.ToString()
        };
        _minimumSeconds.Minimum = 1;
        ShowSettings(settings);

        ConfigureGrid();
        Controls.Add(BuildLayout());

        _start.Click += StartClicked;
        _forceStart.Click += ForceStartClicked;
        _stop.Click += StopClicked;
        _pause.Click += PauseClicked;
        _save.Click += SaveClicked;
        _reconcile.Click += ReconcileClicked;
        _update.Click += UpdateClicked;
        _rollback.Click += RollbackClicked;
        FormClosing += OnFormClosing;

        ConfigureToolTips();

        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("打开", null, (_, _) => ShowWindow());
        _trayOrders = new ToolStripMenuItem("恢复自动下单", null, (_, _) => ToggleOrdersFromTray());
        trayMenu.Items.Add(_trayOrders);
        trayMenu.Items.Add("退出", null, async (_, _) => await ExitAsync());
        _tray = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "亚信全桌监控",
            Visible = true,
            ContextMenuStrip = trayMenu
        };
        _tray.DoubleClick += (_, _) => ShowWindow();

        AddLog($"授权成功：{license.Username}（本机 {license.MachineId[..12]}）。");
        AddLog("当前策略：" + settings.Strategy.Summary + "。首次使用请启动监控并在 Chrome 中手动登录。");
        _license.Revoked += message => Ui(async () => await RevokedAsync(message));
        _license.RemoteCommandHandler = HandleRemoteCommandAsync;
        _license.Attach(_service, () => _currentSettings);
        if (AppUpdater.ConsumeNotice(store.DirectoryPath) is { } notice) AddLog(notice);
        UpdateCommandState();
        Shown += async (_, _) => await CheckUpdateQuietlyAsync();
    }

    private async Task CheckUpdateQuietlyAsync()
    {
        try
        {
            _availableUpdate = await _updater.CheckAsync();
            if (_availableUpdate is null) return;
            _update.Text = $"更新到 v{_availableUpdate.Version}";
            AddLog($"发现新版本 v{_availableUpdate.Version}，停止监控后点击“更新到 v{_availableUpdate.Version}”即可安装。");
        }
        catch { }
    }

    private async void UpdateClicked(object? sender, EventArgs args)
    {
        if (_updating) return;
        if (_service.IsRunning)
        {
            MessageBox.Show(this, "请先停止监控，再更新程序。", "亚信全桌监控", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        _updating = true;
        UpdateCommandState();
        string originalText = _update.Text;
        try
        {
            _update.Text = "正在检查...";
            UpdateInfo? update = await _updater.CheckAsync();
            _availableUpdate = update;
            if (update is null)
            {
                originalText = "检查更新";
                MessageBox.Show(this, $"当前 v{_updater.CurrentVersion} 已是最新版本。", "亚信全桌监控", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            originalText = $"更新到 v{update.Version}";
            _updater.EnsureInstallable();
            string notes = update.Notes.Length > 0 ? "\n\n更新说明：\n" + update.Notes : "";
            if (MessageBox.Show(this,
                    $"发现新版本 v{update.Version}（当前 v{_updater.CurrentVersion}，约 {update.Size / 1024d / 1024:0.0} MB）。{notes}\n\n"
                    + "更新会下载新程序并替换当前程序，旧版本自动备份，可随时回滚。完成后程序自动重启，需要重新登录。\n\n立即更新？",
                    "亚信全桌监控", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;

            AddLog($"开始下载 v{update.Version}...");
            var progress = new Progress<int>(percent => _update.Text = $"下载中 {percent}%");
            string archive = await _updater.DownloadAsync(update, progress);
            if (_service.IsRunning) throw new InvalidOperationException("监控已启动，更新已取消。");
            _update.Text = "正在安装...";
            await Task.Run(() => _updater.InstallAndRestart(update, archive));
            AddLog($"v{update.Version} 安装完成，程序即将重启。");
            await ExitAsync();
        }
        catch (Exception exception)
        {
            AddLog("更新失败：" + exception.Message);
            MessageBox.Show(this, "更新失败：" + exception.Message, "亚信全桌监控", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _updating = false;
            if (!IsDisposed)
            {
                _update.Text = originalText;
                UpdateCommandState();
            }
        }
    }

    private async void RollbackClicked(object? sender, EventArgs args)
    {
        if (_updating) return;
        if (_service.IsRunning)
        {
            MessageBox.Show(this, "请先停止监控，再回滚版本。", "亚信全桌监控", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        BackupVersion? target = _updater.RollbackTarget();
        if (target is null)
        {
            MessageBox.Show(this, "没有可回滚的备份版本。在线更新后才会产生备份。", "亚信全桌监控", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (MessageBox.Show(this, $"将当前 v{_updater.CurrentVersion} 回滚到备份的 v{target.Version}，程序会自动重启，需要重新登录。\n\n当前版本也会保留备份。确认回滚？",
                "亚信全桌监控", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        _updating = true;
        UpdateCommandState();
        try
        {
            await Task.Run(() => _updater.RollbackAndRestart(target));
            AddLog($"已回滚到 v{target.Version}，程序即将重启。");
            await ExitAsync();
        }
        catch (Exception exception)
        {
            AddLog("回滚失败：" + exception.Message);
            MessageBox.Show(this, "回滚失败：" + exception.Message, "亚信全桌监控", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _updating = false;
            if (!IsDisposed) UpdateCommandState();
        }
    }

    private async Task RevokedAsync(string message)
    {
        AddLog("授权已被撤销：" + message);
        _exiting = true;
        _tray.Visible = false;
        await _service.DisposeAsync();
        MessageBox.Show(this, message + "\n\n监控已停止，程序将退出。", "亚信全桌监控", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        await _license.DisposeAsync();
        Close();
    }

    private Control BuildLayout()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(12) };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 68));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 32));

        var settings = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Padding = new Padding(0, 0, 0, 4) };
        settings.Controls.AddRange([
            SectionLabel("设置"),
            LabelFor("模式"), _mode,
            LabelFor("识别"), .. _patterns.Select(item => (Control)item.Box),
            LabelFor("触发走势"), _triggerSide,
            LabelFor("连续次数"), _streakLength,
            LabelFor("方向"), _direction,
            LabelFor("金额序列"), _stakes,
            LabelFor("四连闲金额"), _playerRunStakes,
            LabelFor("每日上限"), _dailyLimit,
            LabelFor("在途上限"), _reservedLimit,
            LabelFor("安全余量(秒)"), _minimumSeconds,
            _playSound, _save
        ]);

        var commands = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Padding = new Padding(0, 2, 0, 8) };
        commands.Controls.AddRange([
            SectionLabel("运行"), _start, _stop, _pause, _reconcile, _forceStart
        ]);

        var status = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(0, 4, 0, 8) };
        status.Controls.Add(_connection);
        status.Controls.Add(new Label { AutoSize = true, Text = "    " });
        status.Controls.Add(_summary);
        var dataButton = new Button { Text = "数据目录", AutoSize = true, Margin = new Padding(20, 0, 0, 0) };
        dataButton.Click += (_, _) =>
        {
            Directory.CreateDirectory(_store.DirectoryPath);
            Process.Start(new ProcessStartInfo("explorer.exe", _store.DirectoryPath) { UseShellExecute = true });
        };
        status.Controls.Add(dataButton);
        status.Controls.Add(_update);
        status.Controls.Add(_rollback);
        status.SetFlowBreak(_rollback, true);
        status.Controls.Add(_turnover);

        var logGroup = new GroupBox { Text = "运行记录", Dock = DockStyle.Fill, Padding = new Padding(8) };
        logGroup.Controls.Add(_log);
        root.Controls.Add(settings, 0, 0);
        root.Controls.Add(commands, 0, 1);
        root.Controls.Add(status, 0, 2);
        root.Controls.Add(_tables, 0, 3);
        root.Controls.Add(logGroup, 0, 4);
        return root;
    }

    private void ConfigureToolTips()
    {
        _toolTips.SetToolTip(_save, "保存当前设置，不启动监控。");
        _toolTips.SetToolTip(_update, "从授权服务器下载最新版本并替换当前程序，旧版本自动备份。需先停止监控。");
        _toolTips.SetToolTip(_rollback, "恢复到在线更新前备份的旧版本。需先停止监控。");
        _toolTips.SetToolTip(_patterns[0].Box, "最新连续同色达到“连续次数”（默认 6 口），如庄庄庄庄庄庄。顺势买同一边，中了按金额序列加下一档，未中即停，最多买满金额档数。不受“方向”影响。");
        _toolTips.SetToolTip(_patterns[1].Box, "最新 6 口一口一换，如庄闲庄闲庄闲。");
        _toolTips.SetToolTip(_patterns[2].Box, "最新 6 口两口一换，如庄庄闲闲庄庄。");
        _toolTips.SetToolTip(_patterns[3].Box, "最新 9 口三口一换，如庄庄庄闲闲闲庄庄庄。");
        _toolTips.SetToolTip(_patterns[4].Box, "最新 6 口一口两口交替，如庄闲闲庄闲闲，反向时第一档买庄，之后各档买闲。");
        _toolTips.SetToolTip(_patterns[5].Box, "最新 8 口一口三口交替，如庄闲闲闲庄闲闲闲，反向时第一档买庄，之后各档买闲。");
        _toolTips.SetToolTip(_patterns[6].Box, "连续 4 段闲连（每段 2 口及以上，中间庄段长度不限），再出一段庄后出现第一口闲时买闲（预估第 5 段连），如庄闲闲庄闲闲闲庄庄闲闲闲庄庄庄闲闲庄闲。用“四连闲金额”，中则结束；不中就等再见到闲才打下一档，不受“方向”“触发走势”影响。每张桌每靴只触发一次。");
        _toolTips.SetToolTip(_playerRunStakes, "四连闲专用金额序列，逗号分隔，默认 100,300,700,1500。");
        _toolTips.SetToolTip(_start, "使用当前设置启动监控，并恢复上次运行状态。");
        _toolTips.SetToolTip(_stop, "停止监控服务。专用 Chrome 不会关闭。");
        _toolTips.SetToolTip(_pause, "只暂停或恢复新的自动订单；监控和已受理订单继续运行。");
        _toolTips.SetToolTip(_reconcile, "核对状态不明订单，并恢复对应的隔离桌台。");
        _toolTips.SetToolTip(_forceStart, "清空桌台、追注、订单和风险累计状态后启动。");
    }

    private void ConfigureGrid()
    {
        _tables.Dock = DockStyle.Fill;
        _tables.ReadOnly = true;
        _tables.AllowUserToAddRows = false;
        _tables.AllowUserToDeleteRows = false;
        _tables.AllowUserToOrderColumns = true;
        _tables.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _tables.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _tables.RowHeadersVisible = false;
        _tables.Columns.Add("id", "桌台 ID");
        _tables.Columns.Add("name", "桌台");
        _tables.Columns.Add("state", "状态");
        _tables.Columns.Add("shoe", "牌靴");
        _tables.Columns.Add("game", "局号");
        _tables.Columns.Add("run", "最新走势");
        _tables.Columns["run"]!.FillWeight = 250;
        _tables.Columns.Add("chase", "追注任务");
        _tables.Columns.Add("remaining", "剩余秒");
    }

    private void ShowSettings(YaxinSettings settings)
    {
        _mode.SelectedItem = settings.Mode;
        foreach (var (pattern, box) in _patterns) box.Checked = settings.Strategy.Patterns.Contains(pattern);
        _triggerSide.SelectedItem = settings.Strategy.TriggerSide;
        _streakLength.Value = Math.Clamp(settings.Strategy.StreakLength, (int)_streakLength.Minimum, (int)_streakLength.Maximum);
        _direction.SelectedItem = settings.Strategy.Direction;
        _stakes.Text = string.Join(",", settings.Strategy.Stakes.Select(value => value.ToString("0")));
        _playerRunStakes.Text = string.Join(",", settings.Strategy.PlayerRunStakes.Select(value => value.ToString("0")));
        _dailyLimit.Value = Clamp(settings.DailyStakeLimit, _dailyLimit.Maximum);
        _reservedLimit.Value = Clamp(settings.MaxReservedStake, _reservedLimit.Maximum);
        _minimumSeconds.Value = Math.Clamp(settings.MinimumRemainingMilliseconds / 1000, 1, 60);
        _playSound.Checked = settings.PlayAcceptedSound;
    }

    private async void StartClicked(object? sender, EventArgs args)
    {
        try
        {
            YaxinSettings settings = ReadSettings(requireLiveConfirmation: true);
            _service.UpdateSettings(settings);
            _store.SaveSettings(settings);
            _currentSettings = settings;
            StartService("正在启动专用 Chrome 和监控服务...");
            await Task.CompletedTask;
        }
        catch (Exception exception) { ShowError(exception.Message); }
    }

    private async void ForceStartClicked(object? sender, EventArgs args)
    {
        try
        {
            YaxinSettings settings = ReadSettings(requireLiveConfirmation: false);
            DialogResult result = MessageBox.Show(
                "重置状态并启动会清空上次保存的桌台、追注、未完成订单、当日累计金额和防重复状态，" +
                "然后按网页最新数据重新判断。设置、日志和订单审计不会删除。\n\n" +
                "如果网站仍有未完成订单，重置后可能造成重复下注。请先核对网站订单记录。\n\n" +
                $"模式：{ModeText(settings.Mode)}\n策略：{settings.Strategy.Summary}\n" +
                $"每日上限：{settings.DailyStakeLimit:0.##}\n在途上限：{settings.MaxReservedStake:0.##}\n\n确认重置状态并启动？",
                "确认重置状态并启动", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (result != DialogResult.Yes) return;

            _service.ResetRuntimeState(settings);
            _store.SaveSettings(settings);
            _currentSettings = settings;
            StartService("正在重置运行状态并启动专用 Chrome 和监控服务...");
            await Task.CompletedTask;
        }
        catch (Exception exception) { ShowError(exception.Message); }
    }

    private void StartService(string message)
    {
        _service.Start(Path.Combine(_store.DirectoryPath, "chrome-profile"));
        SetSettingsEnabled(false);
        UpdateCommandState();
        AddLog(message);
    }

    private async void StopClicked(object? sender, EventArgs args)
    {
        _stop.Enabled = false;
        await _service.StopAsync();
        SetSettingsEnabled(true);
        UpdateCommandState();
    }

    private void PauseClicked(object? sender, EventArgs args)
    {
        try
        {
            if (_service.OrdersPaused) _service.ResumeOrders();
            else _service.PauseOrders();
            UpdateCommandState();
        }
        catch (Exception exception) { ShowError(exception.Message); }
    }

    // 手机远程指令：切到界面线程执行，和点按钮走同样的检查与界面刷新。
    private Task<string> HandleRemoteCommandAsync(RemoteCommand command)
    {
        var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Ui(async () =>
        {
            try { completion.SetResult(await RunRemoteCommandAsync(command)); }
            catch (Exception exception) { completion.SetException(exception); }
        });
        return completion.Task;
    }

    private async Task<string> RunRemoteCommandAsync(RemoteCommand command)
    {
        AddLog($"收到手机指令：{command.ActionText}。");
        try
        {
            switch (command.Action)
            {
                case "save-settings":
                case "start":
                case "reset-start":
                {
                    if (_service.IsRunning)
                    {
                        if (command.Action == "start" && command.Settings is null) return "监控已在运行。";
                        throw new InvalidOperationException("请先停止监控再修改设置。");
                    }
                    if (_updating) throw new InvalidOperationException("电脑上正在更新程序，暂不能修改设置或启动监控。");
                    YaxinSettings settings = command.Settings?.ToSettings(_currentSettings) ?? _currentSettings;
                    if (command.Action == "reset-start") _service.ResetRuntimeState(settings);
                    else if (command.Settings is not null) _service.UpdateSettings(settings);
                    if (command.Settings is not null || command.Action == "reset-start")
                    {
                        _store.SaveSettings(settings);
                        _currentSettings = settings;
                        ShowSettings(settings);
                        AddLog("手机远程保存设置：" + settings.Strategy.Summary + "。");
                    }
                    if (command.Action == "save-settings") return "设置已保存。";
                    StartService(command.Action == "reset-start" ? "手机远程重置状态并启动专用 Chrome 和监控服务..."
                        : "手机远程启动：启动专用 Chrome 和监控服务...");
                    return command.Action == "reset-start" ? "已重置状态并启动，等待网站连接。" : "已启动，等待网站连接。";
                }
                case "stop":
                    if (!_service.IsRunning) return "监控未运行。";
                    _stop.Enabled = false;
                    await _service.StopAsync();
                    SetSettingsEnabled(true);
                    UpdateCommandState();
                    return "监控已停止。";
                case "pause-orders":
                case "resume-orders":
                    if (!_service.IsRunning || _currentSettings.Mode != MonitorMode.Live)
                        throw new InvalidOperationException("只有真实模式运行中才能暂停或恢复自动下单。");
                    if (command.Action == "pause-orders") _service.PauseOrders("手机远程暂停");
                    else _service.ResumeOrders();
                    UpdateCommandState();
                    return command.Action == "pause-orders" ? "自动下单已暂停。" : "自动下单已恢复。";
                case "reconcile":
                {
                    if (!Enum.TryParse(command.Resolution, out ManualOrderResolution resolution) || string.IsNullOrEmpty(command.OrderKey))
                        throw new ArgumentException("对账参数无效。");
                    await Task.Run(() => _service.ResolveOrder(command.OrderKey, resolution));
                    UpdateCommandState();
                    return "对账完成。";
                }
                default:
                    throw new InvalidOperationException("不支持的操作。");
            }
        }
        catch (Exception exception)
        {
            AddLog($"手机指令未执行：{exception.Message}");
            throw;
        }
    }

    private void SaveClicked(object? sender, EventArgs args)
    {
        try
        {
            YaxinSettings settings = ReadSettings(requireLiveConfirmation: true);
            _service.UpdateSettings(settings);
            _store.SaveSettings(settings);
            _currentSettings = settings;
            AddLog("设置已保存。");
        }
        catch (Exception exception) { ShowError(exception.Message); }
    }

    // 读取和处理订单都要等监控线程释放状态锁并写盘，放到后台执行，避免界面卡住。
    private async void ReconcileClicked(object? sender, EventArgs args)
    {
        _reconciling = true;
        UpdateCommandState();
        try
        {
            IReadOnlyList<ReconciliationOrderView> orders = await Task.Run(_service.GetReconciliationOrders);
            if (orders.Count == 0)
            {
                MessageBox.Show(this, "没有需要人工对账的订单。", "订单对账",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            int index = 0;
            foreach (ReconciliationOrderView order in orders)
            {
                ManualOrderResolution? resolution = ShowReconciliationDialog(this, order, ++index, orders.Count);
                if (resolution is null) break;
                try
                {
                    await Task.Run(() => _service.ResolveOrder(order.OrderKey, resolution.Value));
                }
                catch (InvalidOperationException exception)
                {
                    // 打开对话框期间订单可能已被自动对账处理，跳过继续下一笔。
                    AddLog($"订单 {order.OrderKey} 未处理：{exception.Message}");
                }
            }

            int remaining = (await Task.Run(_service.GetReconciliationOrders)).Count;
            if (remaining == 0)
                MessageBox.Show(this, "待对账订单已全部处理。", "订单对账",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            else
                AddLog($"仍有 {remaining} 笔订单待对账。");
        }
        catch (Exception exception) { ShowError(exception.Message); }
        finally
        {
            _reconciling = false;
            if (!IsDisposed) UpdateCommandState();
        }
    }

    private static ManualOrderResolution? ShowReconciliationDialog(IWin32Window owner, ReconciliationOrderView order, int position, int total)
    {
        using var dialog = new Form
        {
            Text = "订单对账",
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            ClientSize = new Size(620, 285),
            Font = SystemFonts.MessageBoxFont
        };
        var text = new Label
        {
            AutoSize = false,
            Location = new Point(18, 16),
            Size = new Size(584, 190),
            Text = $"请先在网站订单记录中核对这笔订单，再选择处理结果。第 {position} / {total} 笔待对账订单。\n\n" +
                $"状态：{(order.Status == "SettlementPending" ? "待外部结算" : "状态不明")}\n" +
                $"桌台：{order.TableId}\n方向：{SideText(order.Side)}\n金额：{order.Amount:0.##}\n档位：第 {order.Attempt} 档\n" +
                $"创建时间：{order.CreatedAt.LocalDateTime:yyyy-MM-dd HH:mm:ss}\n订单键：{order.OrderKey}\n\n" +
                "订单仍在等待结算或无法确认时，请选择“暂不处理”。"
        };
        var notPlaced = new Button
        {
            Text = "确认未下注", AutoSize = true, Location = new Point(250, 230),
            Enabled = order.Status == "Unknown"
        };
        var settled = new Button { Text = "确认已结算", AutoSize = true, Location = new Point(365, 230) };
        var cancel = new Button { Text = "暂不处理", AutoSize = true, Location = new Point(490, 230), DialogResult = DialogResult.Cancel };
        ManualOrderResolution? result = null;
        notPlaced.Click += (_, _) => { result = ManualOrderResolution.ConfirmedNotPlaced; dialog.DialogResult = DialogResult.OK; };
        settled.Click += (_, _) => { result = ManualOrderResolution.ConfirmedSettled; dialog.DialogResult = DialogResult.OK; };
        dialog.Controls.AddRange([text, notPlaced, settled, cancel]);
        dialog.CancelButton = cancel;
        return dialog.ShowDialog(owner) == DialogResult.OK ? result : null;
    }

    private static decimal[] ParseStakes(string text) => text.Split([',', '，', ';', '；', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(item => decimal.TryParse(item, out decimal amount) ? amount : throw new ArgumentException($"无法识别金额：{item}"))
        .ToArray();

    private YaxinSettings ReadSettings(bool requireLiveConfirmation)
    {
        MonitorMode mode = _mode.SelectedItem is MonitorMode value ? value : MonitorMode.ReadOnly;
        StrategyTriggerSide triggerSide = _triggerSide.SelectedItem is StrategyTriggerSide trigger
            ? trigger : StrategyTriggerSide.Both;
        StrategyDirection direction = _direction.SelectedItem is StrategyDirection selectedDirection
            ? selectedDirection : StrategyDirection.Opposite;
        decimal[] stakes = ParseStakes(_stakes.Text);
        decimal[] playerRunStakes = ParseStakes(_playerRunStakes.Text);
        var strategy = new StrategySettings
        {
            Patterns = _patterns.Where(item => item.Box.Checked).Select(item => item.Pattern).ToArray(),
            TriggerSide = triggerSide,
            StreakLength = checked((int)_streakLength.Value),
            Direction = direction,
            Stakes = stakes,
            PlayerRunStakes = playerRunStakes
        };
        var settings = _currentSettings with
        {
            Mode = mode,
            DailyStakeLimit = _dailyLimit.Value,
            MaxReservedStake = _reservedLimit.Value,
            MinimumRemainingMilliseconds = checked((int)_minimumSeconds.Value * 1000),
            PlayAcceptedSound = _playSound.Checked,
            Strategy = strategy
        };
        settings.Validate();
        if (mode == MonitorMode.Live && requireLiveConfirmation)
        {
            DialogResult result = MessageBox.Show(
                $"真实模式会按当前策略自动提交订单。\n\n策略：{strategy.Summary}\n每日上限：{settings.DailyStakeLimit:0.##}\n在途上限：{settings.MaxReservedStake:0.##}\n\n保存真实模式设置？",
                "确认真实模式", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (result != DialogResult.Yes) throw new OperationCanceledException("已取消真实模式设置。");
        }
        return settings;
    }

    // 与网站投注记录一致的简写：≥1000 显示为 K（最多三位小数）。
    private static string KNumber(decimal value) =>
        Math.Abs(value) >= 1000 ? (value / 1000).ToString("0.###") + "K" : value.ToString("0.##");

    private static string DescribeTurnover(BridgeTurnover? turnover)
    {
        static string Part(string label, TurnoverSummary? x) => x is null ? $"{label} 暂无数据"
            : $"{label}  投注：{KNumber(x.Bet)}  洗码量：{KNumber(x.Valid)}  输赢：{KNumber(x.WinLost)}  （{x.Count} 笔）";
        if (turnover is null) return "网站码量  等待网站数据...";
        string text = $"网站码量（今日 12:00 起 / 本周一 12:00 起）\n{Part("今日", turnover.Today)}\n{Part("本周", turnover.Week)}";
        return string.IsNullOrEmpty(turnover.Error) ? text : text + "\n查询失败：" + turnover.Error;
    }

    private void ApplySnapshot(ServiceSnapshot snapshot)
    {
        _summary.Text = $"桌台 {snapshot.Tables.Count} · 余额 {snapshot.Balance:0.##} · 本地今日 {snapshot.DailyStake:0.##} · 在途 {snapshot.ReservedStake:0.##} · {snapshot.Bundle}";
        _turnover.Text = DescribeTurnover(snapshot.SiteTurnover);
        int firstDisplayedIndex = _tables.FirstDisplayedScrollingRowIndex;
        _tables.SuspendLayout();
        _tables.Rows.Clear();
        foreach (TableViewState row in snapshot.Tables)
            _tables.Rows.Add(row.TableId, row.Name, row.State, row.ShoeSeq, row.GameSeq, row.LatestRun,
                row.Chase, row.RemainingSeconds);
        if (firstDisplayedIndex >= 0 && _tables.Rows.Count > 0)
            _tables.FirstDisplayedScrollingRowIndex = Math.Min(firstDisplayedIndex, _tables.Rows.Count - 1);
        _tables.ResumeLayout();
        UpdateCommandState();
    }

    private void AddLog(string message)
    {
        _log.AppendText($"{DateTime.Now:HH:mm:ss} {message}{Environment.NewLine}");
        if (_log.Lines.Length > 1000)
            _log.Lines = _log.Lines[^800..];
    }

    private bool _reconciling;

    private void UpdateCommandState()
    {
        bool running = _service.IsRunning;
        bool live = _currentSettings.Mode == MonitorMode.Live;
        string orderCommand = _service.OrdersPaused ? "恢复自动下单" : "暂停自动下单";
        _start.Enabled = !running && !_updating;
        _stop.Enabled = running;
        _forceStart.Enabled = !running && !_updating;
        _update.Enabled = !_updating;
        _rollback.Enabled = !running && !_updating;
        _pause.Enabled = running && live;
        _reconcile.Enabled = _service.PendingReconciliationCount > 0 && !_reconciling;
        _pause.Text = orderCommand;
        _trayOrders.Enabled = running && live;
        _trayOrders.Text = orderCommand;
    }

    private void SetSettingsEnabled(bool enabled)
    {
        _mode.Enabled = enabled;
        foreach (var (_, box) in _patterns) box.Enabled = enabled;
        _triggerSide.Enabled = enabled;
        _streakLength.Enabled = enabled;
        _direction.Enabled = enabled;
        _stakes.Enabled = enabled;
        _playerRunStakes.Enabled = enabled;
        _dailyLimit.Enabled = enabled;
        _reservedLimit.Enabled = enabled;
        _minimumSeconds.Enabled = enabled;
        _playSound.Enabled = enabled;
        _save.Enabled = enabled;
    }

    private void ToggleOrdersFromTray()
    {
        try
        {
            if (_service.OrdersPaused) _service.ResumeOrders();
            else _service.PauseOrders();
            Ui(UpdateCommandState);
        }
        catch (Exception exception) { Ui(() => ShowError(exception.Message)); }
    }

    private void ShowWindow()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs args)
    {
        if (_exiting) return;
        args.Cancel = true;
        Hide();
        _tray.ShowBalloonTip(1500, "亚信全桌监控", "程序继续在系统托盘运行。", ToolTipIcon.Info);
    }

    private async Task ExitAsync()
    {
        _exiting = true;
        _tray.Visible = false;
        await _service.DisposeAsync();
        await _license.FlushAsync();
        await _license.DisposeAsync();
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _toolTips.Dispose();
            _tray?.Dispose();
        }
        base.Dispose(disposing);
    }

    private void Ui(Action action)
    {
        if (IsDisposed) return;
        if (InvokeRequired) BeginInvoke(action); else action();
    }

    private static Label LabelFor(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(10, 7, 2, 0) };
    private static Label SectionLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Font = new Font(SystemFonts.MessageBoxFont!, FontStyle.Bold),
        Margin = new Padding(0, 7, 8, 0)
    };
    private static NumericUpDown NumberBox(decimal maximum) => new() { Minimum = 0, Maximum = maximum, DecimalPlaces = 0, Width = 90, ThousandsSeparator = true };
    private static decimal Clamp(decimal value, decimal maximum) => Math.Min(Math.Max(value, 0), maximum);
    private static string SideText(BetSide side) => side == BetSide.Banker ? "庄" : "闲";
    private static string ModeText(MonitorMode mode) => mode switch
    {
        MonitorMode.ReadOnly => "只读",
        MonitorMode.Simulation => "模拟",
        MonitorMode.Live => "真实",
        _ => mode.ToString()
    };
    private static void ShowError(string message) => MessageBox.Show(message, "亚信全桌监控", MessageBoxButtons.OK, MessageBoxIcon.Error);
}
