using System.Net.NetworkInformation;

namespace UsbTetherManager;

internal sealed partial class MainForm : Form
{
    private const int MaxUiLogLines = 200;
    private enum Work { Poll, Diagnose, Enable, Disable, Recover }

    private readonly DiagnosticLog log = new(Path.Combine(LocalData.Folder, "logs"));
    private readonly RecoveryBudget budget = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly System.Windows.Forms.Timer timer = new();
    private readonly NotifyIcon tray;
    private readonly ToolStripMenuItem trayAuto = new();
    private readonly Dictionary<StatusIconKind, Icon> statusIcons = new();
    private readonly bool startInTray;
    private Settings settings = LocalData.ReadSettings();
    private Totals totals = LocalData.Load("totals.json", new Totals());
    private Snapshot? latest;
    private DateTimeOffset? connectedSince;
    private DateTimeOffset? outageSince;
    private DateTimeOffset? autoAppliedAt;
    private DateTimeOffset? lastSampleAt;
    private DateTimeOffset lastPeriodicPrune = DateTimeOffset.Now;
    private string trackedSerial = "";
    private bool onceConnected;
    private bool updatingTarget;
    private bool operating;
    private Work? activeWork;
    private Task? pollTask;
    private CancellationTokenSource? pollCts;
    private int uiLogLines;
    private bool exiting;

    internal bool IsPolling => pollTask != null;
    internal bool IsOperating => operating;
    internal StatusIconKind CurrentIconKind => currentIconKind;

    public MainForm(bool startInTray)
    {
        this.startInTray = startInTray;
        DoubleBuffered = true;
        foreach (var kind in Enum.GetValues<StatusIconKind>())
            statusIcons[kind] = FluentUi.CreateStatusIcon(kind);
        SuspendLayout();
        Text = $"USB Tether Manager {FluentUi.AppVersion}";
        Icon = statusIcons[StatusIconKind.Idle];
        ClientSize = new(1140, 792);
        MinimumSize = new(820, 560);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Microsoft YaHei UI", 9.5f);
        BackColor = FluentUi.Canvas;
        ForeColor = FluentUi.Ink;
        BuildLayout();
        AutoScaleDimensions = new(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ResumeLayout(false);

        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("打开主窗口", null, (_, _) => Reveal());
        trayMenu.Items.Add("立即诊断", null, async (_, _) => { Reveal(); await RunActionAsync(Work.Diagnose); });
        trayAuto.Click += (_, _) => ToggleAuto();
        trayMenu.Items.Add(trayAuto);
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add("退出", null, (_, _) => Exit());
        tray = new NotifyIcon { Text = "USB Tether Manager · 等待连接", Icon = statusIcons[StatusIconKind.Idle], ContextMenuStrip = trayMenu, Visible = true };
        tray.DoubleClick += (_, _) => Reveal();
        log.Line += DisplayLog;
        target.SelectionChangeCommitted += (_, _) => SelectTarget();
        share.Click += async (_, _) => await RunActionAsync(ShareAction(latest));
        diagnose.Click += async (_, _) => await RunActionAsync(Work.Diagnose);
        recover.Click += async (_, _) => await RunActionAsync(Work.Recover);
        auto.Click += (_, _) => ToggleAuto();
        preferences.Click += (_, _) => OpenSettings();
        timer.Interval = settings.IntervalSeconds * 1000;
        timer.Tick += (_, _) => StartBackgroundPoll();
        RefreshButtons();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ActiveControl = null;
        if (startInTray)
            Hide();
        var adb = Adb.Find(settings.AdbPath);
        log.Write($"程序启动（v{FluentUi.AppVersion}）；官方 ADB 路径：{(adb.Length > 0 ? adb : "未配置")}；自动恢复：{(settings.AutoRecover ? "开启" : "暂停")}");
        timer.Start();
        StartBackgroundPoll();
    }

    private Adb ConfiguredAdb() => new(Adb.Find(settings.AdbPath));

    private void StartBackgroundPoll()
    {
        if (operating || pollTask != null || exiting)
            return;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        pollCts = cts;
        pollTask = RunPollAsync(cts);
    }

    internal Task RunBackgroundPollAsync(Func<CancellationToken, Task<Snapshot>> reader)
    {
        if (operating || pollTask != null || exiting)
            return Task.CompletedTask;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        pollCts = cts;
        pollTask = RunPollCoreAsync(cts, reader, allowAutoRecover: false);
        return pollTask;
    }

    private Task RunPollAsync(CancellationTokenSource cts) =>
        RunPollCoreAsync(cts, token => ReadAsync(ConfiguredAdb(), token), allowAutoRecover: true);

    private async Task RunPollCoreAsync(CancellationTokenSource cts, Func<CancellationToken, Task<Snapshot>> reader, bool allowAutoRecover)
    {
        var token = cts.Token;
        try
        {
            var current = await reader(token);
            if (token.IsCancellationRequested || operating || exiting)
                return;
            if (settings.TargetSerial.Length == 0 && current.Serial.Length > 0)
                SaveSettings(settings with { TargetSerial = current.Serial });
            var now = DateTimeOffset.Now;
            if (now - lastPeriodicPrune >= DiagnosticLog.PruneInterval)
            {
                lastPeriodicPrune = now;
                log.Prune(now);
            }
            var actionToRun = budget.Observe(current, settings with { AutoRecover = allowAutoRecover && settings.AutoRecover }, now);
            Track(current, now, Work.Poll);
            if (actionToRun != RecoveryAction.None && !token.IsCancellationRequested && !exiting)
            {
                operating = true;
                activeWork = Work.Recover;
                RefreshButtons();
                try
                {
                    var adb = ConfiguredAdb();
                    var applied = await Task.Run(() => Recovery.ExecuteAsync(actionToRun, current, settings, adb, log, lifetime.Token), lifetime.Token);
                    autoAppliedAt = applied ? DateTimeOffset.Now : null;
                    log.Write(applied ? "恢复操作已执行，等待 USB 公网与 DNS 复检" : "恢复操作未确认成功");
                    var checkedState = await ReadAsync(adb, lifetime.Token);
                    var verificationTime = DateTimeOffset.Now;
                    budget.Observe(checkedState, settings with { AutoRecover = false }, verificationTime);
                    Track(checkedState, verificationTime, Work.Diagnose);
                }
                finally
                {
                    operating = false;
                    activeWork = null;
                    RefreshButtons();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            log.Write($"后台检测失败：{ex.GetType().Name} {ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(pollCts, cts))
            {
                pollCts = null;
                pollTask = null;
            }
            cts.Dispose();
            if (exiting && !operating && !IsDisposed)
                Close();
        }
    }

    private async Task CancelPollAsync()
    {
        var pending = pollTask;
        var cts = pollCts;
        if (cts != null)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        if (pending != null)
        {
            try { await pending; }
            catch (OperationCanceledException) { }
        }
    }

    private async Task RunActionAsync(Work work)
    {
        if (operating || exiting)
            return;

        if (work == Work.Disable)
        {
            timer.Stop();
            try
            {
                if (MessageBox.Show(this, "断开目标手机的 USB 网络共享并暂停自动恢复？USB 网络将中断。",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    return;
            }
            finally { if (!exiting) timer.Start(); }
        }

        operating = true;
        activeWork = work;
        RefreshButtons();
        var token = lifetime.Token;
        var adb = ConfiguredAdb();
        try
        {
            await CancelPollAsync();
            if (exiting)
                return;

            if (work is Work.Enable or Work.Disable or Work.Recover)
            {
                var state = await ReadAsync(adb, token);
                autoAppliedAt = null;
                if (work == Work.Disable)
                {
                    SaveSettings(settings with { AutoRecover = false });
                    onceConnected = false;
                    connectedSince = null;
                    outageSince = null;
                    log.Write("用户请求断开共享，自动恢复已暂停");
                    RefreshAutoState();
                }
                if (work == Work.Recover)
                {
                    var action = budget.Choose(state, settings, manual: true);
                    if (action == RecoveryAction.None)
                        log.Write($"手动恢复：{state.Reason}。当前没有可确认的恢复操作");
                    else if (action == RecoveryAction.Enable || MessageBox.Show(this,
                        $"{Recovery.Label(action)}可能短暂中断目标 USB 网络。继续吗？", Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                        await Task.Run(() => Recovery.ExecuteAsync(action, state, settings, adb, log, token), token);
                }
                else
                {
                    var desired = work == Work.Disable ? UsbMode.Off : settings.Mode;
                    if ((desired == UsbMode.Off && state.Phone?.Mode == UsbMode.Off) ||
                        (desired != UsbMode.Off && state.Phone?.Mode == desired && state.Phone.Tethered == true))
                        log.Write($"目标手机已处于所请求的状态；{state.Reason}");
                    else
                        await Task.Run(() => Recovery.ChangeAsync(state, desired, adb, log, token), token);
                }
            }

            var current = await ReadAsync(adb, token);
            if (settings.TargetSerial.Length == 0 && current.Serial.Length > 0)
                SaveSettings(settings with { TargetSerial = current.Serial });
            var now = DateTimeOffset.Now;
            budget.Observe(current, settings with { AutoRecover = false }, now);
            Track(current, now, work);
            if (work == Work.Diagnose)
                await Task.Run(log.WriteWindowsEvents, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            log.Write($"操作失败：{ex.GetType().Name} {ex.Message}");
        }
        finally
        {
            operating = false;
            activeWork = null;
            RefreshButtons();
            if (exiting && !IsDisposed)
                Close();
        }
    }

    private Task<Snapshot> ReadAsync(Adb adb, CancellationToken token) =>
        Task.Run(() => Monitor.ReadAsync(adb, settings.TargetSerial, token), token);

    private void Track(Snapshot current, DateTimeOffset now, Work work)
    {
        if (!Monitor.Same(trackedSerial, current.Serial))
        {
            trackedSerial = current.Serial;
            onceConnected = false;
            connectedSince = null;
            outageSince = null;
            autoAppliedAt = null;
        }
        if (autoAppliedAt != null && now - autoAppliedAt > TimeSpan.FromSeconds(90))
            autoAppliedAt = null;
        if (current.Healthy)
        {
            if (outageSince is { } began)
                log.Write($"USB 连接恢复，断网持续约 {(now - began).TotalSeconds:F0} 秒");
            if (autoAppliedAt != null)
            {
                totals = totals with { Recoveries = totals.Recoveries + 1 };
                WriteTotals();
                log.Write("自动恢复成功：USB 公网及 DNS 复检通过");
                autoAppliedAt = null;
            }
            connectedSince ??= now;
            onceConnected = true;
            outageSince = null;
        }
        else if (budget.Confirmed && onceConnected && outageSince == null)
        {
            outageSince = budget.FirstFailure ?? now;
            connectedSince = null;
            totals = totals with { Outages = totals.Outages + 1, LastReason = current.Reason };
            WriteTotals();
            log.Write($"确认断网，首个失败采样 {outageSince:HH:mm:ss}；{current.Summary}");
            _ = Task.Run(log.WriteWindowsEvents);
        }
        if (work != Work.Poll || latest == null || Signature(latest) != Signature(current))
            log.Write(current.Summary);
        Render(current, now);
        latest = current;
        lastSampleAt = now;
    }

    private static string Signature(Snapshot value) =>
        $"{value.Serial}/{value.Usb?.InstanceId}/{value.Device?.State}/{value.Phone?.Mode}/{value.Phone?.Tethered}/" +
        $"{value.Adapter?.Id}/{value.Adapter?.Status}/{value.Adapter?.Address}/{value.Adapter?.Gateway}/" +
        $"{value.Probe?.Gateway}/{value.Probe?.PublicReachable}/{value.Probe?.Dns}/{value.Fault}/{value.Note}";

    internal void Render(Snapshot state, DateTimeOffset now)
    {
        var items = state.Targets.ToList();
        if (state.Serial.Length > 0 && !items.Any(item => Monitor.Same(item.Serial, state.Serial)))
            items.Add(new(state.Serial, $"上次选择的手机（未连接） · {state.Serial}"));
        if (items.Count == 0 || state.Serial.Length == 0)
            items.Insert(0, new("", items.Count == 0 ? "等待 USB 手机" : "请选择目标设备"));
        if (!target.Items.Cast<Target>().SequenceEqual(items) ||
            target.SelectedItem is not Target selected || !Monitor.Same(selected.Serial, state.Serial))
        {
            updatingTarget = true;
            target.BeginUpdate();
            target.Items.Clear();
            target.Items.AddRange(items.Cast<object>().ToArray());
            target.SelectedIndex = items.FindIndex(item => Monitor.Same(item.Serial, state.Serial));
            target.EndUpdate();
            updatingTarget = false;
        }

        var model = state.Phone?.Name;
        Set("手机型号", string.IsNullOrEmpty(model) ? state.Usb?.Name ?? "未连接手机" : model);
        var (connection, pillFill, tone, connected) = ConnectionSummary(state);
        connectionBadge.UpdateState(connection, pillFill, tone, withDot: true, dot: tone);
        if (heroFill != pillFill || heroStroke != tone || heroConnected != connected)
        {
            heroFill = pillFill;
            heroStroke = tone;
            heroConnected = connected;
            heroMarker.Invalidate();
        }

        var metaParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(state.Phone?.Android))
            metaParts.Add($"Android {state.Phone.Android}");
        if (!string.IsNullOrWhiteSpace(state.Phone?.Miui))
            metaParts.Add($"MIUI {state.Phone.Miui}");
        if (state.Phone?.Mode is UsbMode.Rndis or UsbMode.Ncm)
            metaParts.Add(state.Phone.Mode.ToString().ToUpperInvariant());
        var metaText = string.Join(" · ", metaParts);
        if (metaText.Length > 0)
        {
            deviceMetaBadge.UpdateState(metaText, FluentUi.NeutralSoft, FluentUi.Muted);
            if (!deviceMetaBadge.Visible) deviceMetaBadge.Visible = true;
        }
        else if (deviceMetaBadge.Visible)
        {
            deviceMetaBadge.Visible = false;
        }

        monitorBadge.UpdateState($"上次检测 {now:HH:mm:ss}", FluentUi.NeutralSoft, FluentUi.Muted,
            withDot: true, dot: state.Healthy ? FluentUi.Success : FluentUi.Accent);

        var usbText = state.Usb != null ? "已连接" : state.Fault == Fault.UsbUnknown ? "未知" : "等待连接";
        Set("USB 连接", usbText, state.Usb != null ? FluentUi.Success : state.Fault == Fault.UsbUnknown ? FluentUi.Warning : FluentUi.Muted);

        var (adbText, adbTone) = state.Device?.State switch
        {
            "device" => ("已授权", FluentUi.Success),
            "unauthorized" => ("等待手机确认授权", FluentUi.Warning),
            "offline" => ("离线", FluentUi.Warning),
            null => (state.Note.Length > 0 ? "不可用（见日志）" : "未连接", state.Note.Length > 0 ? FluentUi.Warning : FluentUi.Muted),
            var other => (other, FluentUi.Warning)
        };
        Set("ADB 状态", adbText, adbTone);

        var (shareText, shareTone) = state.Phone switch
        {
            { Mode: UsbMode.Off } => ("已关闭", FluentUi.Muted),
            { Mode: UsbMode.Rndis or UsbMode.Ncm, Tethered: true } phone => ($"已开启（{phone.Mode.ToString().ToUpperInvariant()}）", FluentUi.Success),
            { Mode: UsbMode.Rndis or UsbMode.Ncm } phone => ($"{phone.Mode.ToString().ToUpperInvariant()}（服务{(phone.Tethered == false ? "未启动" : "未知")}）", FluentUi.Warning),
            _ when state.Healthy => ("共享链路已验证", FluentUi.Success),
            _ => ("未确认", FluentUi.Muted)
        };
        Set("手机共享", shareText, shareTone);

        var nicText = state.Adapter is { } nic ? $"{nic.Name} · {(nic.Status == OperationalStatus.Up ? "已就绪" : "未就绪")}" : "未匹配";
        var nicTone = state.Adapter is { Status: OperationalStatus.Up } ? FluentUi.Ink : state.Adapter != null ? FluentUi.Warning : FluentUi.Muted;
        Set("USB 网卡", nicText, nicTone);

        var ipText = $"{state.Adapter?.Address?.ToString() ?? "—"} / {state.Adapter?.Gateway?.ToString() ?? "—"}";
        Set("IPv4 / 网关", ipText, state.Adapter?.Address != null ? FluentUi.Ink : FluentUi.Muted);

        var probeText = state.Probe is { } probe ? $"{probe.PublicReachable}/{probe.PublicTotal} 可达 / " +
            (probe.Dns is true ? "正常" : probe.Dns is false ? "失败" : "未测") : "未测";
        var probeTone = state.Probe is { PublicReachable: > 0, Dns: true } ? FluentUi.Success :
            state.Probe != null ? FluentUi.Warning : FluentUi.Muted;
        Set("公网 / DNS", probeText, probeTone);

        var gwText = state.Probe == null ? "未测" : state.Probe.Gateway ? "有响应" : "ICMP 无响应";
        Set("手机网关", gwText, state.Probe == null ? FluentUi.Muted : state.Probe.Gateway ? FluentUi.Success : FluentUi.Warning);

        var seconds = lastSampleAt is { } sampled ? (now - sampled).TotalSeconds : 0;
        if (state.Adapter is { Status: OperationalStatus.Up } next && latest?.Adapter is { Status: OperationalStatus.Up } before &&
            next.Id == before.Id && seconds > 0 && next.Sent >= before.Sent && next.Received >= before.Received)
        {
            Set("上传", Speed((next.Sent - before.Sent) / seconds), FluentUi.Ink);
            Set("下载", Speed((next.Received - before.Received) / seconds), FluentUi.Ink);
        }
        else
        {
            Set("上传", "—", FluentUi.SoftMuted);
            Set("下载", "—", FluentUi.SoftMuted);
        }
        Set("连接时长", connectedSince is { } since ? $"{(int)(now - since).TotalHours:00}:{now - since:mm\\:ss}" : "—",
            connectedSince != null ? FluentUi.Ink : FluentUi.SoftMuted);
        Set("累计断网", totals.Outages.ToString(), totals.Outages > 0 ? FluentUi.Warning : FluentUi.Ink);
        metricCards["累计断网"].AccentStrip = totals.Outages > 0 ? FluentUi.Warning : FluentUi.SoftMuted;
        Set("自动恢复成功", $"{totals.Recoveries} 次", totals.Recoveries > 0 ? FluentUi.Success : FluentUi.Muted);
        Set("最近故障", totals.LastReason, totals.LastReason == "—" ? FluentUi.Muted : FluentUi.Warning);

        var reasonText = state.Reason + (budget.Status.Length == 0 ? "" : " · " + budget.Status);
        var reasonTone = state.Healthy ? FluentUi.Success :
            state.Fault is Fault.ShareOff or Fault.NoDevice ? FluentUi.Muted : FluentUi.Warning;
        Set("当前诊断", reasonText, reasonTone);
        UpdateStatusIcon(state);
        RefreshAutoState();
        RefreshShare(state);
    }

    internal static StatusIconKind ClassifyIcon(Snapshot? state, bool isOperating)
    {
        if (isOperating)
            return StatusIconKind.Working;
        if (state == null)
            return StatusIconKind.Idle;
        if (state.Healthy)
            return StatusIconKind.Healthy;
        return state.Fault switch
        {
            Fault.ShareOff or Fault.NoDevice => StatusIconKind.Idle,
            Fault.TargetRequired => StatusIconKind.Working,
            Fault.AdbUnavailable or Fault.UsbUnknown => StatusIconKind.Warning,
            _ => StatusIconKind.Error
        };
    }

    private void UpdateStatusIcon(Snapshot? state)
    {
        var kind = ClassifyIcon(state, operating);
        var label = operating ? "操作进行中" : state == null ? "等待连接" : ConnectionSummary(state).Text;
        var tooltip = $"USB Tether Manager · {label}";
        if (tooltip.Length > 63)
            tooltip = tooltip[..63];
        if (tray.Text != tooltip)
            tray.Text = tooltip;
        if (currentIconKind == kind)
            return;
        currentIconKind = kind;
        var icon = statusIcons[kind];
        Icon = icon;
        tray.Icon = icon;
        headerLogo.Invalidate();
    }

    private void Set(string label, string? value, Color? color = null)
    {
        var item = status[label];
        var next = value ?? "—";
        if (item.Text != next)
        {
            item.Text = next;
            item.AccessibleDescription = next;
            if (tooltips.GetToolTip(item) != next)
                tooltips.SetToolTip(item, next);
        }
        if (color is { } fore)
        {
            var effective = SystemInformation.HighContrast ? FluentUi.Ink : fore;
            if (item.ForeColor != effective)
                item.ForeColor = effective;
        }
    }

    private static string Speed(double bytes) => bytes >= 1024 * 1024 ? $"{bytes / (1024 * 1024):F2} MiB/s" :
        bytes >= 1024 ? $"{bytes / 1024:F1} KiB/s" : $"{bytes:F0} B/s";

    private void SelectTarget()
    {
        if (updatingTarget || operating || target.SelectedItem is not Target picked || picked.Serial.Length == 0)
            return;
        SaveSettings(settings with { TargetSerial = picked.Serial });
        log.Write($"用户选择目标：{picked.Label}");
        _ = RunActionAsync(Work.Diagnose);
    }

    private void RefreshButtons()
    {
        var idle = !operating;
        SetEnabled(target, idle);
        SetEnabled(diagnose, idle);
        SetEnabled(recover, idle);
        SetEnabled(preferences, idle);
        SetEnabled(auto, idle);
        if (trayAuto.Enabled != idle) trayAuto.Enabled = idle;

        var diagnoseText = activeWork == Work.Diagnose ? "诊断中…" : "立即诊断";
        if (diagnose.Text != diagnoseText) diagnose.Text = diagnoseText;
        var recoverText = activeWork == Work.Recover ? "恢复中…" : "手动恢复";
        if (recover.Text != recoverText) recover.Text = recoverText;

        RefreshAutoState();
        RefreshShare(latest);
        UpdateStatusIcon(latest);
    }

    private void RefreshAutoState()
    {
        if (auto.Checked != settings.AutoRecover)
            auto.Checked = settings.AutoRecover;
        autoBadge.UpdateState(
            settings.AutoRecover ? "已启用" : "已暂停",
            settings.AutoRecover ? FluentUi.SuccessSoft : FluentUi.NeutralSoft,
            settings.AutoRecover ? FluentUi.Success : FluentUi.Muted);
        recoveryCard.AccentStrip = settings.AutoRecover ? FluentUi.Success : Color.Transparent;
        var statusText = settings.AutoRecover
            ? $"共享关闭或异常时按冷却策略自动恢复 · 每 {settings.IntervalSeconds} 秒检测"
            : "已暂停 · 仍持续监测 USB 连接与网络状态";
        if (autoStatus.Text != statusText)
            autoStatus.Text = statusText;
        var trayText = settings.AutoRecover ? "暂停自动恢复" : "启用自动恢复";
        if (trayAuto.Text != trayText)
            trayAuto.Text = trayText;
    }

    private static Work ShareAction(Snapshot? state) =>
        state?.Phone is { Mode: UsbMode.Rndis or UsbMode.Ncm, Tethered: not false } || state?.Healthy == true
            ? Work.Disable : Work.Enable;

    private void RefreshShare(Snapshot? state)
    {
        var disconnect = ShareAction(state) == Work.Disable;
        string nextText = activeWork switch
        {
            Work.Enable => "正在开启…",
            Work.Disable => "正在断开…",
            _ => disconnect ? "断开共享" :
                state?.Phone is { Mode: UsbMode.Rndis or UsbMode.Ncm, Tethered: false } ? "重新开启共享" : "开启共享"
        };
        if (share.Text != nextText)
            share.Text = nextText;
        share.SetAppearance(disconnect ? FluentButtonStyle.DangerOutline : FluentButtonStyle.Primary);
        SetEnabled(share, !operating && state?.Device?.Ready == true);
    }

    private static void SetEnabled(Control control, bool enabled)
    {
        if (control.Enabled != enabled)
            control.Enabled = enabled;
    }

    private void ToggleAuto()
    {
        if (operating || exiting)
            return;
        if (!settings.AutoRecover)
        {
            timer.Stop();
            try
            {
                if (MessageBox.Show(this, "允许程序在目标 USB 共享关闭时通过 ADB 自动开启共享？USB 和 ADB 可能短暂重连。",
                    "授权自动恢复", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    return;
            }
            finally { if (!exiting) timer.Start(); }
        }
        SaveSettings(settings with { AutoRecover = !settings.AutoRecover });
        log.Write(settings.AutoRecover ? "自动恢复已启用" : "自动恢复已暂停");
        RefreshAutoState();
    }

    private void OpenSettings()
    {
        if (operating || exiting)
            return;
        timer.Stop();
        try { pollCts?.Cancel(); } catch (ObjectDisposedException) { }
        try
        {
            using var form = new SettingsForm(settings);
            if (form.ShowDialog(this) == DialogResult.OK)
            {
                SaveSettings(form.Result);
                timer.Interval = settings.IntervalSeconds * 1000;
                RefreshAutoState();
                _ = RunActionAsync(Work.Diagnose);
            }
        }
        finally { if (!exiting) timer.Start(); }
    }

    private void SaveSettings(Settings value)
    {
        settings = value;
        try { LocalData.Save("settings.json", value); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Write($"配置写入失败：{ex.Message}"); }
    }

    private void WriteTotals()
    {
        try { LocalData.Save("totals.json", totals); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Write($"统计写入失败：{ex.Message}"); }
    }

    internal void AppendLogLineForTest(string line) => DisplayLog(line);

    private void DisplayLog(string line)
    {
        if (!IsHandleCreated || IsDisposed)
            return;
        if (InvokeRequired)
        {
            try { BeginInvoke(() => DisplayLog(line)); }
            catch (InvalidOperationException) { }
            return;
        }
        var display = FormatUiLogLine(line);
        if (logView.TextLength == 0)
            uiLogLines = 0;
        else
            logView.AppendText(Environment.NewLine);
        logView.AppendText(display);
        uiLogLines++;
        if (uiLogLines > MaxUiLogLines)
        {
            var excess = uiLogLines - MaxUiLogLines;
            var text = logView.Text;
            var cut = 0;
            for (var i = 0; i < excess && cut >= 0; i++)
            {
                var next = text.IndexOf('\n', cut);
                cut = next < 0 ? -1 : next + 1;
            }
            if (cut > 0)
            {
                logView.ReadOnly = false;
                logView.Select(0, cut);
                logView.SelectedText = "";
                logView.ReadOnly = true;
                uiLogLines = MaxUiLogLines;
            }
        }
        logView.SelectionStart = logView.TextLength;
        logView.ScrollToCaret();
    }

    private static string FormatUiLogLine(string line)
    {
        // Compact "2026-12-10 00:25:12 +08:00  ..." to "00:25:12  ..." in the UI panel while keeping full timestamps on disk.
        if (line.Length >= 28 && line[4] == '-' && line[7] == '-' && line[10] == ' ' && line[13] == ':' && line[16] == ':' && line[26] == ' ')
            return line.Substring(11, 8) + "  " + line[28..];
        return line;
    }

    private void ClearLogs()
    {
        if (MessageBox.Show(this, "清空当前日志显示并删除本地历史诊断日志文件？", "清空日志",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        log.Clear();
        logView.Clear();
        uiLogLines = 0;
        log.Write("用户已手动清空诊断日志");
    }

    private void OpenLogFolder()
    {
        var path = Path.Combine(LocalData.Folder, "logs");
        try
        {
            Directory.CreateDirectory(path);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { log.Write($"打开日志目录失败：{ex.Message}"); }
    }

    private void Export()
    {
        using var dialog = new SaveFileDialog { Filter = "ZIP 压缩文件|*.zip", FileName = $"usb-tether-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        try { log.Export(dialog.FileName); log.Write($"诊断日志已导出：{dialog.FileName}"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Write($"导出失败：{ex.Message}"); }
    }

    private void Reveal()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    internal void Exit()
    {
        exiting = true;
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!exiting && e.CloseReason == CloseReason.UserClosing && settings.CloseToTray)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        exiting = true;
        timer.Stop();
        lifetime.Cancel();
        if (operating && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            log.Write("正在结束本次操作，随后退出");
            return;
        }
        tray.Visible = false;
        log.Write("程序退出，保留当前手机共享状态");
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Dispose();
            tray?.ContextMenuStrip?.Dispose();
            tray?.Dispose();
            foreach (var icon in statusIcons.Values)
                icon.Dispose();
            statusIcons.Clear();
            lifetime.Dispose();
            tooltips.Dispose();
        }
        base.Dispose(disposing);
    }
}
