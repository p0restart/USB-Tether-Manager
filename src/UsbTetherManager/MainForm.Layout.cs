using System.Drawing.Drawing2D;

namespace UsbTetherManager;

internal sealed partial class MainForm
{
    private readonly ComboBox target = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        Anchor = AnchorStyles.Left | AnchorStyles.Right,
        Margin = Padding.Empty,
        AccessibleName = "目标手机"
    };
    private readonly RichTextBox logView = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        WordWrap = true,
        BorderStyle = BorderStyle.None,
        AccessibleName = "运行日志",
        DetectUrls = false,
        Margin = Padding.Empty
    };
    private readonly Dictionary<string, Label> status = new();
    private readonly Dictionary<string, FluentCard> metricCards = new();
    private readonly ToolTip tooltips = new();
    private readonly FluentButton share = new("开启共享", FluentButtonStyle.Primary);
    private readonly FluentButton diagnose = new("立即诊断");
    private readonly FluentButton recover = new("手动恢复", FluentButtonStyle.Outline);
    private readonly FluentToggle auto = new("自动恢复") { AutoCheck = false };
    private readonly FluentButton preferences = new("设置");
    private readonly FluentBadge connectionBadge = new("等待手机连接");
    private readonly FluentBadge deviceMetaBadge = new("", 8.2f, FontStyle.Regular) { Visible = false };
    private readonly FluentBadge monitorBadge = new("每 5 秒监测", 8.2f, FontStyle.Regular);
    private readonly FluentBadge autoBadge = new("已暂停", 8.2f, FontStyle.Bold);
    private readonly Label autoStatus = FluentUi.Label("", FluentUi.Muted, 9f);
    private readonly BufferedPanel headerLogo = new() { Size = new(32, 32), Margin = new(0, 2, 10, 0) };
    private readonly BufferedPanel heroMarker = new() { Size = new(50, 50), Margin = Padding.Empty, Anchor = AnchorStyles.Left };
    private FluentCard recoveryCard = null!;
    private Color heroFill = FluentUi.NeutralSoft;
    private Color heroStroke = FluentUi.Muted;
    private bool heroConnected;
    private StatusIconKind currentIconKind = StatusIconKind.Idle;

    private void BuildLayout()
    {
        var scroll = new BufferedPanel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = FluentUi.Canvas };
        var page = FluentUi.Rows(42, 8, 142, 8, 70, 8, 62, 8, 186, 8, 224);
        page.Dock = DockStyle.Top;
        page.AutoSize = true;
        page.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        page.Padding = new(18, 10, 18, 12);
        scroll.Controls.Add(page);
        Controls.Add(scroll);

        page.Controls.Add(BuildHeader(), 0, 0);
        page.Controls.Add(BuildConnectionCard(), 0, 2);
        page.Controls.Add(BuildMetricsRow(), 0, 4);
        page.Controls.Add(BuildRecoveryCard(), 0, 6);
        page.Controls.Add(BuildDetailsCard(), 0, 8);
        page.Controls.Add(BuildLogCard(), 0, 10);
    }

    private Control BuildHeader()
    {
        var heading = TwoColumns(288);

        var brand = new BufferedFlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new(0, 4, 0, 0)
        };
        headerLogo.Paint += (_, e) =>
        {
            var scale = headerLogo.DeviceDpi / 96f;
            e.Graphics.Clear(FluentUi.Canvas);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var badgeColor = SystemInformation.HighContrast ? SystemColors.Highlight : FluentUi.StatusIconColor(currentIconKind);
            FluentUi.Rounded(e.Graphics, new(.5f, .5f, headerLogo.Width - 1.5f, headerLogo.Height - 1.5f), 8 * scale, badgeColor, Color.Transparent);
            var cx = headerLogo.Width / 2f;
            var cy = headerLogo.Height / 2f;
            FluentUi.Rounded(e.Graphics, new(cx - 6 * scale, cy - 9.5f * scale, 12 * scale, 19 * scale),
                2.5f * scale, Color.Transparent, Color.White, Math.Max(1.4f, 1.5f * scale));
            using var pen = new Pen(Color.White, Math.Max(1.4f, 1.5f * scale)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            e.Graphics.DrawLine(pen, cx - 2.4f * scale, cy + 5.8f * scale, cx + 2.4f * scale, cy + 5.8f * scale);
            if (currentIconKind == StatusIconKind.Healthy)
            {
                e.Graphics.DrawLines(pen, [
                    new PointF(cx - 3.2f * scale, cy - 1.2f * scale),
                    new PointF(cx - 0.6f * scale, cy + 1.5f * scale),
                    new PointF(cx + 3.6f * scale, cy - 3.6f * scale)
                ]);
            }
            else if (currentIconKind == StatusIconKind.Error)
            {
                e.Graphics.DrawLine(pen, cx - 2.6f * scale, cy - 3.6f * scale, cx + 2.6f * scale, cy + 1.6f * scale);
                e.Graphics.DrawLine(pen, cx + 2.6f * scale, cy - 3.6f * scale, cx - 2.6f * scale, cy + 1.6f * scale);
            }
            else if (currentIconKind == StatusIconKind.Warning)
            {
                e.Graphics.DrawLine(pen, cx, cy - 4.2f * scale, cx, cy + 0.2f * scale);
                using var dot = new SolidBrush(Color.White);
                e.Graphics.FillEllipse(dot, cx - 1.2f * scale, cy + 1.8f * scale, 2.4f * scale, 2.4f * scale);
            }
            else if (currentIconKind == StatusIconKind.Working)
            {
                e.Graphics.DrawLine(pen, cx, cy - 5f * scale, cx, cy + 1f * scale);
            }
        };
        var title = new Label
        {
            Text = "USB 网络共享",
            ForeColor = FluentUi.Ink,
            Font = new Font("Microsoft YaHei UI", 18.5f, FontStyle.Bold),
            AutoSize = true,
            Margin = new(0, 0, 10, 0),
            TextAlign = ContentAlignment.MiddleLeft
        };
        var version = new FluentBadge($"v{FluentUi.AppVersion}", 8.2f, FontStyle.Bold) { Margin = new(0, 8, 0, 0) };
        version.UpdateState($"v{FluentUi.AppVersion}", FluentUi.AccentSoft, FluentUi.Accent);
        brand.Controls.Add(headerLogo);
        brand.Controls.Add(title);
        brand.Controls.Add(version);
        heading.Controls.Add(brand, 0, 0);

        var right = new BufferedFlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Padding = new(0, 4, 0, 0)
        };
        preferences.Size = new(82, 34);
        preferences.Margin = Padding.Empty;
        monitorBadge.Margin = new(0, 5, 10, 0);
        monitorBadge.UpdateState($"每 {settings.IntervalSeconds} 秒监测", FluentUi.NeutralSoft, FluentUi.Muted, withDot: true, dot: FluentUi.Accent);
        right.Controls.Add(preferences);
        right.Controls.Add(monitorBadge);
        heading.Controls.Add(right, 1, 0);
        return heading;
    }

    private Control BuildConnectionCard()
    {
        var card = new FluentCard(new(18, 10, 18, 9));
        var grid = FluentUi.Rows(74, 1, -1);

        var top = TwoColumns(236);
        var identity = new BufferedTableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 2, RowCount = 1 };
        identity.RowStyles.Add(new(SizeType.Percent, 100));
        identity.ColumnStyles.Add(new(SizeType.Absolute, 64));
        identity.ColumnStyles.Add(new(SizeType.Percent, 100));

        heroMarker.Paint += (_, e) =>
        {
            var scale = heroMarker.DeviceDpi / 96f;
            var center = new PointF(heroMarker.Width / 2f, heroMarker.Height / 2f);
            e.Graphics.Clear(FluentUi.Surface);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var fill = SystemInformation.HighContrast ? SystemColors.Window : heroFill;
            var stroke = SystemInformation.HighContrast ? SystemColors.WindowText : heroStroke;
            var border = SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(40, stroke);
            FluentUi.Rounded(e.Graphics, new(.5f, .5f, heroMarker.Width - 1.5f, heroMarker.Height - 1.5f), 11 * scale, fill, border);
            FluentUi.Rounded(e.Graphics, new(center.X - 8.5f * scale, center.Y - 13 * scale, 17 * scale, 26 * scale),
                3.5f * scale, Color.Transparent, stroke, Math.Max(1.4f, 1.6f * scale));
            using var pen = new Pen(stroke, Math.Max(1.4f, 1.6f * scale)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            e.Graphics.DrawLine(pen, center.X - 3.2f * scale, center.Y + 8 * scale, center.X + 3.2f * scale, center.Y + 8 * scale);
            if (heroConnected)
            {
                using var checkPen = new Pen(stroke, Math.Max(1.4f, 1.6f * scale)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                e.Graphics.DrawLines(checkPen, [
                    new PointF(center.X - 3.6f * scale, center.Y - 1.2f * scale),
                    new PointF(center.X - 0.8f * scale, center.Y + 1.8f * scale),
                    new PointF(center.X + 4.2f * scale, center.Y - 3.8f * scale)
                ]);
            }
        };
        identity.Controls.Add(heroMarker, 0, 0);

        var description = FluentUi.Rows(28, 40, -1);
        var badgeRow = new BufferedFlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new(0, 2, 0, 0)
        };
        connectionBadge.Margin = new(0, 0, 8, 0);
        connectionBadge.UpdateState("等待手机连接", FluentUi.NeutralSoft, FluentUi.Muted, withDot: true);
        deviceMetaBadge.Margin = Padding.Empty;
        badgeRow.Controls.Add(connectionBadge);
        badgeRow.Controls.Add(deviceMetaBadge);
        description.Controls.Add(badgeRow, 0, 0);
        description.Controls.Add(Value("手机型号", 17.5f, FontStyle.Bold, "未连接手机"), 0, 1);
        identity.Controls.Add(description, 1, 0);
        top.Controls.Add(identity, 0, 0);

        var actions = new BufferedFlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = new(0, 18, 0, 0),
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false
        };
        share.Size = new(118, 38);
        share.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
        diagnose.Size = new(98, 38);
        diagnose.Margin = new(0, 0, 10, 0);
        actions.Controls.Add(share);
        actions.Controls.Add(diagnose);
        top.Controls.Add(actions, 1, 0);
        grid.Controls.Add(top, 0, 0);
        grid.Controls.Add(FluentUi.Divider(), 0, 1);

        var bottom = TwoColumns(380);
        var reason = Value("当前诊断", 9.2f, text: "正在读取 USB 连接");
        reason.ForeColor = FluentUi.Muted;
        reason.Margin = new(0, 5, 16, 0);
        bottom.Controls.Add(reason, 0, 0);

        var chooser = new BufferedTableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = new(0, 5, 0, 0),
            ColumnCount = 2,
            RowCount = 1
        };
        chooser.RowStyles.Add(new(SizeType.Percent, 100));
        chooser.ColumnStyles.Add(new(SizeType.Absolute, 66));
        chooser.ColumnStyles.Add(new(SizeType.Percent, 100));
        chooser.Controls.Add(FluentUi.Label("目标手机", FluentUi.Muted, 9f), 0, 0);
        target.Items.Add(new Target("", "等待 USB 手机"));
        target.SelectedIndex = 0;
        chooser.Controls.Add(target, 1, 0);
        bottom.Controls.Add(chooser, 1, 0);
        grid.Controls.Add(bottom, 0, 2);

        card.Controls.Add(grid);
        return card;
    }

    private Control BuildMetricsRow()
    {
        var metrics = new BufferedTableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 4, RowCount = 1 };
        metrics.RowStyles.Add(new(SizeType.Percent, 100));
        var specs = new[]
        {
            ("下载", "↓  下载速率", FluentUi.Accent),
            ("上传", "↑  上传速率", Color.FromArgb(79, 70, 229)),
            ("连接时长", "连接时长", FluentUi.Success),
            ("累计断网", "累计断网", FluentUi.SoftMuted)
        };
        for (var i = 0; i < specs.Length; i++)
        {
            var (key, title, strip) = specs[i];
            metrics.ColumnStyles.Add(new(SizeType.Percent, 25));
            var card = new FluentCard(new(16, 9, 10, 9))
            {
                Margin = i < 3 ? new(0, 0, 10, 0) : Padding.Empty,
                AccentStrip = strip
            };
            metricCards[key] = card;
            var content = FluentUi.Rows(22, -1);
            content.Controls.Add(FluentUi.Label(title, FluentUi.Muted, 8.8f), 0, 0);
            content.Controls.Add(Value(key, 14f, FontStyle.Bold), 0, 1);
            card.Controls.Add(content);
            metrics.Controls.Add(card, i, 0);
        }
        return metrics;
    }

    private Control BuildRecoveryCard()
    {
        recoveryCard = new FluentCard(new(18, 7, 18, 7));
        var recoveryGrid = TwoColumns(60);
        var recoveryText = FluentUi.Rows(26, -1);

        var titleRow = new BufferedFlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false
        };
        var title = new Label
        {
            Text = "自动恢复",
            ForeColor = FluentUi.Ink,
            Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold),
            AutoSize = true,
            Margin = new(0, 3, 8, 0)
        };
        autoBadge.Margin = new(0, 2, 0, 0);
        autoBadge.UpdateState("已暂停", FluentUi.NeutralSoft, FluentUi.Muted);
        titleRow.Controls.Add(title);
        titleRow.Controls.Add(autoBadge);

        recoveryText.Controls.Add(titleRow, 0, 0);
        recoveryText.Controls.Add(autoStatus, 0, 1);
        recoveryGrid.Controls.Add(recoveryText, 0, 0);
        recoveryGrid.Controls.Add(auto, 1, 0);
        recoveryCard.Controls.Add(recoveryGrid);
        return recoveryCard;
    }

    private Control BuildDetailsCard()
    {
        var card = new FluentCard(new(18, 8, 18, 8));
        var content = FluentUi.Rows(34, 1, 3, 102, 1, -1);

        var header = TwoColumns(112);
        var titleRow = new BufferedFlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new(0, 5, 0, 0)
        };
        titleRow.Controls.Add(new Label
        {
            Text = "连接详情",
            ForeColor = FluentUi.Ink,
            Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold),
            AutoSize = true,
            Margin = new(0, 0, 10, 0)
        });
        titleRow.Controls.Add(new Label
        {
            Text = "实时接口与链路诊断",
            ForeColor = FluentUi.SoftMuted,
            Font = new Font("Microsoft YaHei UI", 8.5f),
            AutoSize = true,
            Margin = new(0, 3, 0, 0)
        });
        header.Controls.Add(titleRow, 0, 0);
        recover.Size = new(94, 30);
        recover.MinimumSize = new(86, 28);
        recover.Font = new Font("Microsoft YaHei UI", 9f);
        recover.Anchor = AnchorStyles.Right;
        header.Controls.Add(recover, 1, 0);
        content.Controls.Add(header, 0, 0);
        content.Controls.Add(FluentUi.Divider(), 0, 1);

        var grid = new BufferedTableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 4, RowCount = 4 };
        foreach (var (mode, size) in new[] { (SizeType.Absolute, 96), (SizeType.Percent, 50), (SizeType.Absolute, 104), (SizeType.Percent, 50) })
            grid.ColumnStyles.Add(new(mode, size));
        for (var i = 0; i < 4; i++)
            grid.RowStyles.Add(new(SizeType.Percent, 25));

        var names = new[] { "USB 连接", "ADB 状态", "手机共享", "USB 网卡", "IPv4 / 网关", "公网 / DNS", "手机网关", "自动恢复成功" };
        for (var i = 0; i < names.Length; i++)
        {
            var label = names[i];
            var col = i % 2 * 2;
            var keyLabel = FluentUi.Label(label, FluentUi.Muted, 9f);
            if (col == 2)
                keyLabel.Padding = new(14, 0, 0, 0);
            var valLabel = Value(label, 9.2f);
            valLabel.Padding = new(0, 0, 8, 0);
            grid.Controls.Add(keyLabel, col, i / 2);
            grid.Controls.Add(valLabel, col + 1, i / 2);
        }
        content.Controls.Add(grid, 0, 3);
        content.Controls.Add(FluentUi.Divider(), 0, 4);

        var failure = new BufferedTableLayoutPanel { Dock = DockStyle.Fill, Margin = new(0, 3, 0, 0), ColumnCount = 2, RowCount = 1 };
        failure.RowStyles.Add(new(SizeType.Percent, 100));
        failure.ColumnStyles.Add(new(SizeType.Absolute, 96));
        failure.ColumnStyles.Add(new(SizeType.Percent, 100));
        failure.Controls.Add(FluentUi.Label("最近故障", FluentUi.Muted, 9f), 0, 0);
        failure.Controls.Add(Value("最近故障", 9.2f), 1, 0);
        content.Controls.Add(failure, 0, 5);

        card.Controls.Add(content);
        return card;
    }

    private Control BuildLogCard()
    {
        var card = new FluentCard(new(18, 9, 18, 11));
        var content = FluentUi.Rows(34, 6, -1);

        var header = TwoColumns(336);
        var titleRow = new BufferedFlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new(0, 4, 0, 0)
        };
        titleRow.Controls.Add(new Label
        {
            Text = "运行日志",
            ForeColor = FluentUi.Ink,
            Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold),
            AutoSize = true,
            Margin = new(0, 0, 10, 0)
        });
        titleRow.Controls.Add(new Label
        {
            Text = $"保留最近 {MaxUiLogLines} 条 · 本地 ≤ {log.MaxTotalKilobytes} KB · {log.RetentionDays} 天自动清理",
            ForeColor = FluentUi.SoftMuted,
            Font = new Font("Microsoft YaHei UI", 8.4f),
            AutoSize = true,
            Margin = new(0, 3, 0, 0)
        });
        header.Controls.Add(titleRow, 0, 0);

        var links = new BufferedFlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Padding = new(0, 1, 0, 0)
        };
        var export = new FluentButton("导出诊断 ZIP", FluentButtonStyle.Text)
        {
            Size = new(110, 30),
            MinimumSize = new(96, 28),
            Font = new Font("Microsoft YaHei UI", 9f)
        };
        var history = new FluentButton("打开历史日志", FluentButtonStyle.Text)
        {
            Size = new(110, 30),
            MinimumSize = new(96, 28),
            Font = new Font("Microsoft YaHei UI", 9f),
            Margin = new(0, 0, 4, 0)
        };
        var clear = new FluentButton("清空日志", FluentButtonStyle.Text)
        {
            Size = new(82, 30),
            MinimumSize = new(74, 28),
            Font = new Font("Microsoft YaHei UI", 9f),
            Margin = new(0, 0, 4, 0)
        };
        export.Click += (_, _) => Export();
        history.Click += (_, _) => OpenLogFolder();
        clear.Click += (_, _) => ClearLogs();
        links.Controls.Add(export);
        links.Controls.Add(history);
        links.Controls.Add(clear);
        header.Controls.Add(links, 1, 0);
        content.Controls.Add(header, 0, 0);

        var logBox = new FluentInsetBox(new(10, 7, 10, 7));
        logView.Font = new Font("Microsoft YaHei UI", 8.8f);
        logView.BackColor = FluentUi.SubtleSurface;
        logView.ForeColor = FluentUi.Ink;
        logBox.Controls.Add(logView);
        content.Controls.Add(logBox, 0, 2);

        card.Controls.Add(content);
        return card;
    }

    private Label Value(string name, float size = 9.5f, FontStyle style = FontStyle.Regular, string text = "—")
    {
        var value = FluentUi.Label(text, FluentUi.Ink, size, style);
        value.AutoEllipsis = true;
        value.AccessibleName = name;
        status.Add(name, value);
        return value;
    }

    private static TableLayoutPanel TwoColumns(int rightWidth)
    {
        var row = new BufferedTableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 2, RowCount = 1 };
        row.RowStyles.Add(new(SizeType.Percent, 100));
        row.ColumnStyles.Add(new(SizeType.Percent, 100));
        row.ColumnStyles.Add(new(SizeType.Absolute, rightWidth));
        return row;
    }

    private static (string Text, Color PillFill, Color Tone, bool Connected) ConnectionSummary(Snapshot state)
    {
        if (state.Healthy)
            return ("联网正常", FluentUi.SuccessSoft, FluentUi.Success, true);
        return state.Fault switch
        {
            Fault.ShareOff => ("共享已关闭", FluentUi.NeutralSoft, FluentUi.Muted, false),
            Fault.NoDevice => ("等待手机连接", FluentUi.NeutralSoft, FluentUi.Muted, false),
            Fault.TargetRequired => ("请选择目标手机", FluentUi.AccentSoft, FluentUi.Accent, false),
            Fault.AdbUnavailable when state.Device?.State == "unauthorized" => ("等待 ADB 授权", FluentUi.WarningSoft, FluentUi.Warning, false),
            Fault.UsbUnknown or Fault.Unknown => ("连接状态待确认", FluentUi.WarningSoft, FluentUi.Warning, false),
            _ => ("连接异常", FluentUi.WarningSoft, FluentUi.Warning, false)
        };
    }
}
