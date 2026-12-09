namespace UsbTetherManager;

internal sealed class SettingsForm : Form
{
    private readonly TextBox adbPath = new()
    {
        BorderStyle = BorderStyle.None,
        BackColor = FluentUi.SubtleSurface,
        ForeColor = FluentUi.Ink,
        AccessibleName = "官方 adb.exe"
    };
    private readonly NumericUpDown interval = new() { Minimum = 5, Maximum = 60, Width = 84, AccessibleName = "检测间隔（秒）" };
    private readonly NumericUpDown cooldown = new() { Minimum = 15, Maximum = 300, Width = 84, AccessibleName = "恢复冷却（秒）" };
    private readonly ComboBox mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140, AccessibleName = "手机共享模式" };
    private readonly FluentToggle advanced = new("允许高级恢复");
    private readonly FluentToggle closeToTray = new("关闭窗口后在托盘继续运行");
    private readonly FluentToggle startup = new("登录 Windows 时启动到托盘");
    private readonly Settings original;
    private readonly bool initialStartup;
    public Settings Result { get; private set; }

    public SettingsForm(Settings settings)
    {
        original = Result = settings;
        DoubleBuffered = true;
        SuspendLayout();
        Text = "设置";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new(644, 628);
        Font = new Font("Microsoft YaHei UI", 9.5f);
        BackColor = FluentUi.Canvas;
        ForeColor = FluentUi.Ink;
        adbPath.Text = settings.AdbPath;
        interval.Value = settings.IntervalSeconds;
        cooldown.Value = settings.CooldownSeconds;
        mode.Items.AddRange(["RNDIS（默认）", "NCM"]);
        mode.SelectedIndex = settings.Mode == UsbMode.Ncm ? 1 : 0;
        advanced.Checked = settings.AdvancedRecovery;
        closeToTray.Checked = settings.CloseToTray;
        try { startup.Checked = initialStartup = LocalData.IsStartupEnabled(); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            startup.Enabled = false;
            startup.AccessibleDescription = "当前账号无法读取 Windows 登录启动设置";
        }

        BuildLayout();
        AutoScaleDimensions = new(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ResumeLayout(false);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ActiveControl = null;
    }

    private void BuildLayout()
    {
        var page = FluentUi.Rows(50, 134, 12, 208, 12, 128, -1);
        page.Padding = new(24, 14, 24, 14);
        page.Controls.Add(FluentUi.Label("设置", FluentUi.Ink, 20, FontStyle.Bold), 0, 0);
        Controls.Add(page);

        var browse = new FluentButton("浏览…") { Size = new(86, 32), MinimumSize = new(78, 30), Anchor = AnchorStyles.Right };
        browse.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Filter = "ADB 可执行文件 (adb.exe)|adb.exe", CheckFileExists = true };
            if (dialog.ShowDialog(this) == DialogResult.OK)
                adbPath.Text = dialog.FileName;
        };
        var adbBox = new FluentInsetBox(new(10, 6, 10, 5))
        {
            Dock = DockStyle.None,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Height = 32
        };
        adbPath.Dock = DockStyle.Fill;
        adbBox.Controls.Add(adbPath);

        var adbEditor = new BufferedTableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 2, RowCount = 1 };
        adbEditor.RowStyles.Add(new(SizeType.Percent, 100));
        adbEditor.ColumnStyles.Add(new(SizeType.Percent, 100));
        adbEditor.ColumnStyles.Add(new(SizeType.Absolute, 96));
        adbEditor.Controls.Add(adbBox, 0, 0);
        adbEditor.Controls.Add(browse, 1, 0);

        page.Controls.Add(Section("手机与 ADB", [
            Setting("官方 adb.exe", adbEditor, 404), Setting("手机共享模式", mode, 148)], [42, 38]), 0, 1);
        page.Controls.Add(Section("检测与恢复", [
            Setting("检测间隔（秒）", interval, 92), Setting("恢复冷却（秒）", cooldown, 92),
            Setting("允许高级恢复", advanced, 58, "DHCP 续租、重启网卡或重建共享可能短暂中断 USB 网络。")],
            [38, 38, 70]), 0, 3);
        page.Controls.Add(Section("后台运行", [
            Setting("关闭窗口后在托盘继续运行", closeToTray, 58),
            Setting(startup.Enabled ? "登录 Windows 时启动到托盘" : "登录自启动（权限受限）", startup, 58)], [38, 38]), 0, 5);

        var footer = new BufferedTableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new(0, 14, 0, 0), ColumnCount = 2, RowCount = 1 };
        footer.RowStyles.Add(new(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new(SizeType.Absolute, 220));
        footer.Controls.Add(FluentUi.Label($"USB Tether Manager  v{FluentUi.AppVersion}", FluentUi.SoftMuted, 8.5f), 0, 0);

        var buttons = new BufferedFlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            Margin = Padding.Empty,
            WrapContents = false
        };
        var save = new FluentButton("保存", FluentButtonStyle.Primary) { Size = new(94, 36), Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold) };
        var cancel = new FluentButton("取消") { Size = new(94, 36), Margin = new(0, 0, 10, 0), DialogResult = DialogResult.Cancel };
        buttons.Controls.Add(save);
        buttons.Controls.Add(cancel);
        footer.Controls.Add(buttons, 1, 0);
        page.Controls.Add(footer, 0, 6);

        AcceptButton = save;
        CancelButton = cancel;
        save.Click += (_, _) => Save();
    }

    private static Control Section(string title, Control[] rows, int[] heights)
    {
        var card = new FluentCard(new(18, 9, 18, 9));
        var rowHeights = new List<int> { 30 };
        for (var i = 0; i < rows.Length; i++)
        {
            rowHeights.Add(1);
            rowHeights.Add(heights[i]);
        }
        var content = FluentUi.Rows(rowHeights.ToArray());
        content.Controls.Add(FluentUi.Label(title, FluentUi.Ink, 10.5f, FontStyle.Bold), 0, 0);
        for (var i = 0; i < rows.Length; i++)
        {
            content.Controls.Add(FluentUi.Divider(), 0, i * 2 + 1);
            content.Controls.Add(rows[i], 0, i * 2 + 2);
        }
        card.Controls.Add(content);
        return card;
    }

    private static Control Setting(string label, Control value, int width, string? description = null)
    {
        var row = new BufferedTableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 2, RowCount = 1 };
        row.RowStyles.Add(new(SizeType.Percent, 100));
        row.ColumnStyles.Add(new(SizeType.Percent, 100));
        row.ColumnStyles.Add(new(SizeType.Absolute, width));
        if (description == null)
            row.Controls.Add(FluentUi.Label(label, FluentUi.Ink, 9.5f), 0, 0);
        else
        {
            var text = FluentUi.Rows(28, -1);
            text.Padding = new(0, 6, 10, 6);
            text.Controls.Add(FluentUi.Label(label, FluentUi.Ink, 9.5f), 0, 0);
            text.Controls.Add(FluentUi.Label(description, FluentUi.Muted, 8.6f), 0, 1);
            row.Controls.Add(text, 0, 0);
        }
        if (value.Dock == DockStyle.None)
            value.Anchor = AnchorStyles.Right;
        row.Controls.Add(value, 1, 0);
        return row;
    }

    private void Save()
    {
        var path = adbPath.Text.Trim().Trim('"');
        if (path.Length != 0 && (!Path.IsPathFullyQualified(path) || Adb.Find(path).Length == 0))
        {
            MessageBox.Show(this, "请选择官方 Platform-Tools 中的 adb.exe。留空时自动查找。");
            return;
        }
        if (advanced.Checked && !original.AdvancedRecovery &&
            MessageBox.Show(this, "允许程序续租目标网卡的 DHCP 租约、重启网卡或重建共享？这些操作可能短暂中断 USB 网络。网卡操作需要管理员权限。",
                "授权高级恢复", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;
        try
        {
            if (startup.Checked != initialStartup)
                LocalData.SetStartup(startup.Checked);
            Result = original with { AdbPath = path, IntervalSeconds = (int)interval.Value, CooldownSeconds = (int)cooldown.Value,
                AdvancedRecovery = advanced.Checked, CloseToTray = closeToTray.Checked, Mode = mode.SelectedIndex == 1 ? UsbMode.Ncm : UsbMode.Rndis };
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            MessageBox.Show(this, $"开机启动设置未写入：{ex.Message}");
        }
    }
}
