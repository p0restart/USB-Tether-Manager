using System.Net;
using System.Net.NetworkInformation;
using UsbTetherManager;
using Monitor = UsbTetherManager.Monitor;

internal static class Program
{
    private static int checks;

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args is ["--gui"])
            {
                RunGuiSmoke();
                return 0;
            }
            if (args is ["--layout", var destination])
            {
                RunLayoutChecks(destination);
                return 0;
            }
            if (args is ["--live", var adbPath, var serial])
                ReadLive(adbPath, serial).GetAwaiter().GetResult();
            else if (args is ["--sharing" or "--advanced" or "--gui-sharing", var sharingAdb, var sharingSerial, var output])
                CheckSharing(sharingAdb, sharingSerial, output, args[0]).GetAwaiter().GetResult();
            else if (args.Length == 0)
                RunSimulatedChecks();
            else
                throw new ArgumentException("Expected --live ADB SERIAL, --sharing ADB SERIAL LOG_DIR, --advanced ADB SERIAL LOG_DIR or --gui.");

            Console.WriteLine($"{checks} checks passed");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void Require(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        checks++;
        Console.WriteLine($"PASS  {name}");
    }

    private static void RunSimulatedChecks()
    {
        var devices = Adb.ParseDevices("List of devices attached\r\nABC device product:apollo model:Redmi_K30S\r\n" +
            "DEF unauthorized transport_id:5\r\nGHI offline\r\n127.0.0.1:5555 device model:Emulator");
        Require(devices is [{ Serial: "ABC", Ready: true, Model: "Redmi K30S" }, { State: "unauthorized" },
            { State: "offline" }, { Serial: "127.0.0.1:5555" }], "ADB lists authorized, unauthorized, offline and TCP transports");
        Require(Adb.ParsePhone(new(0, "@functions\n\n@state\nadb\n@end")).Mode == UsbMode.Off,
            "MIUI blank svc output plus adb sys.usb.state is off");
        Require(Adb.ParsePhone(new(0, "@functions\nrndis\n@state\nrndis,adb\n@end")).Mode == UsbMode.Rndis,
            "RNDIS verification");
        Require(Adb.ParsePhone(new(0, "@functions\nncm\n@state\nncm,adb\n@end")).Mode == UsbMode.Ncm, "NCM verification");
        Require(Adb.ParsePhone(new(0, "@functions\nrndis\n@state\nadb\n@end")).Mode == UsbMode.Unknown,
            "Transitional USB mode remains unknown");
        Require(Adb.ParsePhone(new(1, "error: device offline")).Mode == UsbMode.Unknown, "Failed read stays unknown");
        Require(Adb.ParseService(new(0, "Tether state:\n wlan0 - TetheredState\n rndis0 - AvailableState")) == false,
            "Wi-Fi tethering does not count as USB tethering");
        Require(Adb.ParseService(new(0, "Tether state:\n rndis0 - TetheredState - lastError = 0")) == true,
            "Current tethered USB downstream detected");
        Require(Adb.ParseService(new(0, "Permission Denial")) == null, "Unrecognized tethering dump stays unknown");

        var query = NetworkProbe.BuildDnsQuery("www.example.com");
        var answer = query.Concat(new byte[] { 0xc0, 0x0c, 0, 1, 0, 1, 0, 0, 0, 30, 0, 4, 192, 0, 2, 3 }).ToArray();
        answer[2] = 0x81;
        answer[3] = 0x80;
        answer[7] = 1;
        Require(NetworkProbe.HasDnsAnswer(query, answer), "DNS response with IPv4 answer accepted");
        Require(!NetworkProbe.HasDnsAnswer(query, answer.AsSpan(0, answer.Length - 1)), "Truncated DNS answer rejected");
        answer[1] ^= 1;
        Require(!NetworkProbe.HasDnsAnswer(query, answer), "Unrelated DNS transaction rejected");

        var phone = new UsbPhone("ABC", "Redmi", @"USB\VID_2717&PID_FF88\ABC");
        var device = devices[0];
        var adapter = new UsbAdapter(Guid.NewGuid(), @"USB\VID_2717&PID_FF88&MI_00\test", phone.Serial,
            "USB Ethernet", "RNDIS", OperationalStatus.Up, 9, IPAddress.Parse("192.0.2.2"), IPAddress.Parse("192.0.2.1"),
            [], true, 0, 0);
        var off = Adb.ParsePhone(new(0, "@state\nadb\n@end"));
        var active = Adb.ParsePhone(new(0, "@state\nrndis,adb\n@end")) with { Tethered = true };
        Require(Monitor.Diagnose("", 2, "", null, null, null, 0, null, null).Item1 == Fault.TargetRequired,
            "Two phones require explicit selection");
        Require(Monitor.Diagnose("", 1, phone.Serial, phone, active, device, 2, null, null).Item1 == Fault.Unknown,
            "Ambiguous adapters stay unknown");
        Require(Monitor.Diagnose("", 1, phone.Serial, phone, null, null, 1, adapter, new(true, 1, 3, true, "")).Item1 == Fault.None,
            "Working USB Internet stays healthy when ADB is unavailable");
        Require(Monitor.Diagnose("", 1, phone.Serial, phone, active, device, 1, adapter, new(true, 0, 3, true, "")).Item1 == Fault.NoPublic,
            "All public targets fail but gateway responds");
        Require(Monitor.Diagnose("", 1, phone.Serial, phone, active, device, 1, adapter, new(false, 1, 3, false, "")).Item1 == Fault.Dns,
            "A single reachable public target avoids false Internet failure; DNS reported separately");
        Require(Monitor.Diagnose("", 1, phone.Serial, phone, active, device, 1, adapter, new(false, 0, 3, false, "")).Item1 == Fault.Unknown,
            "Unreachable gateway plus public failure does not invent a cause");

        var settings = new Settings { AutoRecover = true };
        var now = DateTimeOffset.UtcNow;
        var budget = new RecoveryBudget();
        var closed = new Snapshot([new(phone.Serial, phone.Name)], phone.Serial, phone, device, off, null, null, Fault.ShareOff, "off", "");
        var missing = closed with { Usb = null, Device = null, Phone = null, Fault = Fault.NoDevice };
        Require(budget.Observe(missing, settings, now) == RecoveryAction.None &&
            budget.Observe(missing, settings, now.AddSeconds(5)) == RecoveryAction.None &&
            budget.Observe(missing, settings, now.AddSeconds(10)) == RecoveryAction.None, "Physical absence only waits");
        Require(budget.Observe(closed, settings, now.AddSeconds(15)) == RecoveryAction.None &&
            budget.Observe(closed, settings, now.AddSeconds(20)) == RecoveryAction.None &&
            budget.Observe(closed, settings, now.AddSeconds(25)) == RecoveryAction.Enable,
            "Three fresh failures after reinsertion required");
        Require(budget.Observe(closed, settings, now.AddSeconds(30)) == RecoveryAction.None, "Cooldown prevents repeated immediate writes");
        Require(budget.Observe(closed, settings, now.AddSeconds(55)) == RecoveryAction.Enable &&
            budget.Observe(closed, settings, now.AddSeconds(85)) == RecoveryAction.Enable &&
            budget.Observe(closed, settings, now.AddMinutes(20)) == RecoveryAction.None, "Three attempts maximum for one fault episode");
        var unknown = closed with { Fault = Fault.NoPublic };
        Require(budget.Choose(unknown, settings with { AdvancedRecovery = true }, true) == RecoveryAction.None,
            "Neither automatic nor manual recovery resets on upstream-only failure");
        var missingAddress = closed with { Adapter = adapter with { Address = null }, Phone = active, Fault = Fault.NoAddress };
        var advanced = settings with { AdvancedRecovery = true };
        var escalation = new RecoveryBudget();
        Require(escalation.Choose(missingAddress, settings) == RecoveryAction.None, "Advanced adapter actions default to disabled");
        Require(escalation.Observe(missingAddress, advanced, now) == RecoveryAction.None &&
            escalation.Observe(missingAddress, advanced, now.AddSeconds(5)) == RecoveryAction.None &&
            escalation.Observe(missingAddress, advanced, now.AddSeconds(10)) == RecoveryAction.Renew &&
            escalation.Observe(missingAddress, advanced, now.AddSeconds(40)) == RecoveryAction.Restart &&
            escalation.Observe(missingAddress, advanced, now.AddSeconds(70)) == RecoveryAction.Reconnect,
            "Bounded escalation from DHCP to exact-adapter restart to USB re-establishment");
        Require(escalation.Choose(missingAddress with { Adapter = adapter with { Dhcp = false } }, advanced, true)
            == RecoveryAction.Restart, "Static IPv4 configuration is not converted to DHCP");
    }

    private static async Task ReadLive(string path, string serial)
    {
        var state = await Monitor.ReadAsync(new Adb(path), serial, CancellationToken.None);
        Console.WriteLine(state.Summary);
        Require(state.Usb != null, "Windows present USB identity matches the selected serial");
        Require(state.Device?.Ready == true, "USB identity matches the authorized ADB device");
        Require(state.Phone?.Mode != UsbMode.Unknown && state.Phone != null, "Phone USB mode verified");
    }

    private static async Task CheckSharing(string path, string serial, string output, string test)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        if (test == "--advanced")
            Require(Recovery.IsAdministrator(), "Elevated Windows test token");
        var adb = new Adb(path);
        var log = new DiagnosticLog(output);
        log.Line += Console.WriteLine;
        var initial = await Read();
        Require(initial.Phone?.Mode == UsbMode.Off && initial.Device?.Ready == true && initial.Adapter == null,
            "Initial state: authorized USB phone, tethering off");
        try
        {
            Require(await Recovery.ChangeAsync(initial, UsbMode.Rndis, adb, log, CancellationToken.None), "App confirms RNDIS started");
            var on = await WaitForNetwork();
            Require(on.Adapter is { Address: not null, Gateway: not null, Dhcp: true }, "Unique matched Windows USB adapter has IPv4, gateway and DHCP");
            Require(on.Probe is { Gateway: true }, "Gateway responds via USB source IPv4");
            Console.WriteLine("LIVE PROBE " + on.Summary);

            if (test == "--gui-sharing")
            {
                Exception? guiError = null;
                var thread = new Thread(() =>
                {
                    try { RunGuiSmoke(); }
                    catch (Exception ex) { guiError = ex; }
                }) { IsBackground = true };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                Require(thread.Join(TimeSpan.FromSeconds(20)) && guiError == null, guiError?.Message ?? "GUI test finishes");
                var afterExit = await Read();
                Require(afterExit.Phone?.Tethered == true && afterExit.Adapter?.Id == on.Adapter?.Id &&
                    afterExit.Probe is { PublicReachable: > 0, Dns: true }, "Program exit preserved working Android USB sharing");
                return;
            }

            if (test == "--advanced")
            {
                var settings = new Settings { AdvancedRecovery = true };
                Require(await Recovery.ExecuteAsync(RecoveryAction.Renew, on, settings, adb, log, CancellationToken.None),
                    "RenewDHCPLease on the matched adapter");
                on = await WaitForNetwork();
                Require(await Recovery.ExecuteAsync(RecoveryAction.Restart, on, settings, adb, log, CancellationToken.None),
                    "PnP restart of the matched adapter");
                Require((await WaitForNetwork()).Adapter?.Id == on.Adapter?.Id, "Same USB adapter returned after restart");
                return;
            }

            Require(await Recovery.ChangeAsync(on, UsbMode.Off, adb, log, CancellationToken.None), "App confirms manual disconnect");
            var budget = new RecoveryBudget();
            var auto = new Settings { AutoRecover = true };
            for (var i = 1; i <= 3; i++)
            {
                var measured = await Read();
                var action = budget.Observe(measured, auto, DateTimeOffset.Now);
                Require(action == (i == 3 ? RecoveryAction.Enable : RecoveryAction.None), $"Live poll {i}/3 with phone sharing off");
                if (i == 3)
                    Require(await Recovery.ExecuteAsync(action, measured, auto, adb, log, CancellationToken.None), "App executes automatic RNDIS recovery");
                else
                    await Task.Delay(TimeSpan.FromSeconds(5));
            }
            var recovered = await WaitForNetwork();
            Require(recovered.Adapter?.Id == on.Adapter?.Id && recovered.Probe != null, "Network verified on same USB adapter after recovery");
            Require(recovered.Probe is { PublicReachable: > 0, Dns: true }, "Recovered USB public TCP and DNS both respond");
            log.WriteWindowsEvents();
            var zip = Path.Combine(output, "export-check.zip");
            log.Export(zip);
            using var archive = System.IO.Compression.ZipFile.OpenRead(zip);
            Require(archive.GetEntry("diagnostic-0.log") != null, "Diagnostic ZIP export contains live log");
        }
        finally
        {
            var snapshot = await Read();
            if (snapshot.Phone?.Mode != UsbMode.Off)
                Require(await Recovery.ChangeAsync(snapshot, UsbMode.Off, adb, log, CancellationToken.None), "Restored original sharing-off state");
            Require((await Read()).Phone?.Mode == UsbMode.Off, "Initial USB sharing state restored and rechecked");
        }
        return;

        Task<Snapshot> Read() => Monitor.ReadAsync(adb, serial, CancellationToken.None);
        async Task<Snapshot> WaitForNetwork()
        {
            Snapshot current = await Read();
            for (var i = 0; current.Probe == null && i < 9; i++)
            {
                await Task.Delay(TimeSpan.FromSeconds(1));
                current = await Read();
            }
            return current;
        }
    }

    private static void RunGuiSmoke()
    {
        Application.EnableVisualStyles();
        using var form = new MainForm(false);
        using var close = new System.Windows.Forms.Timer { Interval = 3500 };
        close.Tick += (_, _) =>
        {
            close.Stop();
            Require(form.Visible && form.IsHandleCreated, "WinForms main window and message loop");
            form.Exit();
        };
        close.Start();
        Application.Run(form);
        Require(!close.Enabled, "Application exits through the tray exit path");
    }

    private static void RunLayoutChecks(string output)
    {
        Application.EnableVisualStyles();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Directory.CreateDirectory(output);
        using var form = new MainForm(false) { Opacity = 0 };
        form.Show();
        var phone = new UsbPhone("test-phone", "Redmi K30S Ultra", "test-usb");
        var adb = new AdbDevice(phone.Serial, "device", "M2007J3SC");
        var device = new PhoneInfo(UsbMode.Rndis, true, "rndis", "rndis,adb", phone.Name, "V130", "12", "");
        var adapter = new UsbAdapter(Guid.NewGuid(), "test-pnp", phone.Serial, "以太网 9", "Remote NDIS Compatible Device",
            OperationalStatus.Up, 7, IPAddress.Parse("192.168.36.113"), IPAddress.Parse("192.168.36.226"), [], true, 0, 0);
        var connected = new Snapshot([new Target(phone.Serial, "Redmi K30S Ultra · M2007J3SC")], phone.Serial,
            phone, adb, device, adapter, new(true, 2, 4, true, ""), Fault.None, "USB 公网及 DNS 探测通过", "");
        var disconnected = connected with { Phone = device with { Mode = UsbMode.Off, Tethered = false }, Adapter = null, Probe = null,
            Fault = Fault.ShareOff, Reason = "手机 USB 共享功能已关闭" };
        var log = Descendants(form).OfType<RichTextBox>().Single();
        log.Text = "20:15:01  检测到 Redmi K30S Ultra，ADB 已授权\n20:15:06  手机 USB 共享功能已关闭";
        var auto = Descendants(form).OfType<CheckBox>().Single(checkBox => checkBox.AccessibleName == "自动恢复");
        Require(auto.Parent!.ClientRectangle.Contains(auto.Bounds), "Automatic-recovery toggle fits at the display DPI");
        Require(!Descendants(form).OfType<Button>().Any(button => button.Text.Contains("展开") || button.Text.Contains("收起")),
            "No expand or collapse disclosure buttons remain on main window");

        form.Render(disconnected, DateTimeOffset.Now);
        var shareBtn = Descendants(form).OfType<Button>().Single(button => button.Text == "开启共享");
        Require(shareBtn.Enabled, "Inactive sharing presents a usable enable button");
        var ip = Descendants(form).OfType<Label>().Single(label => label.AccessibleName == "IPv4 / 网关");
        var recoverBtn = Descendants(form).OfType<Button>().Single(button => button.Text == "手动恢复");
        Require(ip.Visible && recoverBtn.Visible && log.Visible,
            "Connection details, manual recovery, and run log are all visible by default");
        Capture(form, "WinForms-首页.png");

        // Verify background polling does not disable share or auto-recovery controls (anti-flicker).
        var gate = new TaskCompletionSource<Snapshot>();
        var pollTask = form.RunBackgroundPollAsync(_ => gate.Task);
        Require(form.IsPolling && !form.IsOperating, "Background poll runs without entering operating lock");
        Require(shareBtn.Enabled && auto.Enabled,
            "Share button and auto-recovery toggle remain enabled without flicker during background poll");
        gate.SetResult(connected);
        while (!pollTask.IsCompleted)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        pollTask.GetAwaiter().GetResult();

        var connectedWithTraffic = connected with
        {
            Adapter = adapter with { Received = 6_450_000, Sent = 1_180_000 }
        };
        form.Render(connectedWithTraffic, DateTimeOffset.Now.AddSeconds(5));
        log.Text = "20:15:10  USB 网卡已就绪（以太网 9）\n20:15:12  USB 公网及 DNS 探测通过（2/4 可达）\n20:15:17  后台监测正常，链路稳定";
        Require(Descendants(form).OfType<Button>().Any(button => button.Text == "断开共享" && button.Enabled),
            "Established sharing presents a usable disconnect button");
        Require(ip.Visible && ip.Text.Contains("192.168.36.113"), "Connection details stay visible and show adapter address");
        Capture(form, "WinForms-联网正常.png");

        form.Size = form.MinimumSize;
        var share = Descendants(form).OfType<Button>().Single(button => button.Text == "断开共享");
        var diagnose = Descendants(form).OfType<Button>().Single(button => button.Text == "立即诊断");
        var shareBounds = share.RectangleToScreen(share.ClientRectangle);
        var diagnoseBounds = diagnose.RectangleToScreen(diagnose.ClientRectangle);
        var window = form.RectangleToScreen(form.ClientRectangle);
        Require(window.Contains(shareBounds) && window.Contains(diagnoseBounds) && !shareBounds.IntersectsWith(diagnoseBounds),
            "Primary controls remain separate and visible at the minimum window size");
        Capture(form, "WinForms-最小尺寸.png");

        using var settings = new SettingsForm(new Settings { AdvancedRecovery = true }) { Opacity = 0 };
        settings.Show();
        foreach (var label in new[] { "官方 adb.exe", "允许高级恢复", "关闭窗口后在托盘继续运行", "登录 Windows 时启动到托盘" })
        {
            var input = Descendants(settings).Single(control => control.AccessibleName == label);
            Require(input.Visible && settings.RectangleToScreen(settings.ClientRectangle).Contains(input.RectangleToScreen(input.ClientRectangle)),
                $"Settings input is visible: {label}");
        }
        Require(settings.AcceptButton is Button { Text: "保存" } && settings.CancelButton is Button { Text: "取消" },
            "Settings have keyboard save and cancel actions");
        Capture(settings, "WinForms-设置.png");
        settings.Close();
        form.Exit();
        return;

        void Capture(Form windowToCapture, string name)
        {
            windowToCapture.PerformLayout();
            using var bitmap = new Bitmap(windowToCapture.Width, windowToCapture.Height);
            windowToCapture.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
            var area = windowToCapture.RectangleToScreen(windowToCapture.ClientRectangle);
            area.Offset(-windowToCapture.Left, -windowToCapture.Top);
            using var client = bitmap.Clone(area, bitmap.PixelFormat);
            client.Save(Path.Combine(output, name));
        }

        static IEnumerable<Control> Descendants(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                yield return child;
                foreach (var nested in Descendants(child))
                    yield return nested;
            }
        }
    }
}
