using System.Globalization;
using System.Security.Principal;
using System.Text;

namespace UsbTetherManager;

internal static class Recovery
{
    public static async Task<bool> ExecuteAsync(RecoveryAction action, Snapshot snapshot, Settings settings, Adb adb,
        DiagnosticLog log, CancellationToken token)
    {
        log.Write($"开始{Label(action)}：{snapshot.Serial}");
        if (action == RecoveryAction.Enable)
            return await ChangeAsync(snapshot, settings.Mode, adb, log, token).ConfigureAwait(false);

        if (action == RecoveryAction.Reconnect && snapshot.Phone is { Mode: UsbMode.Rndis or UsbMode.Ncm } phone)
        {
            // Finish the matching enable command once disabling has begun, even if the window is closing.
            token.ThrowIfCancellationRequested();
            if (!await ChangeAsync(snapshot, UsbMode.Off, adb, log, CancellationToken.None).ConfigureAwait(false))
                log.Write("未确认共享关闭，将检查原模式并尝试恢复");
            return await ChangeAsync(snapshot, phone.Mode, adb, log, CancellationToken.None).ConfigureAwait(false);
        }

        if (action is not (RecoveryAction.Renew or RecoveryAction.Restart) || snapshot.Adapter == null)
            return false;
        var inventory = UsbInventory.Read();
        var matches = inventory.Adapters.Where(adapter => Monitor.Same(adapter.Serial, snapshot.Serial)).ToArray();
        var current = matches.Length == 1 ? matches[0] : null;
        if (current == null || current.Id != snapshot.Adapter.Id || !Monitor.Same(current.InstanceId, snapshot.Adapter.InstanceId))
        {
            log.Write("网卡已变化或无法唯一确认，取消网卡操作");
            return false;
        }
        if (!IsAdministrator())
        {
            log.Write("网卡恢复需要管理员权限");
            return false;
        }

        CommandResult result;
        if (action == RecoveryAction.Renew && current.Dhcp)
        {
            // Only the GUID typed by Windows is interpolated. Renew leaves the current lease in place on failure.
            var script = "$ErrorActionPreference = 'Stop'; [Console]::OutputEncoding = [Text.UTF8Encoding]::new(); " +
                $"$n = @(Get-CimInstance Win32_NetworkAdapterConfiguration -Filter \"SettingID='{current.Id:B}'\"); " +
                "if ($n.Count -ne 1 -or -not $n[0].DHCPEnabled) { exit 2 }; " +
                "$r = Invoke-CimMethod -InputObject $n[0] -MethodName RenewDHCPLease; " +
                "Write-Output ('RenewDHCPLease ReturnValue=' + $r.ReturnValue); if ($r.ReturnValue -ne 0) { exit 3 }";
            result = await ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                ["-NoProfile", "-NonInteractive", "-Command", script], TimeSpan.FromSeconds(15), token).ConfigureAwait(false);
        }
        else if (action == RecoveryAction.Restart)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var outputEncoding = Encoding.GetEncoding(CultureInfo.InstalledUICulture.TextInfo.OEMCodePage);
            result = await ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory, "pnputil.exe"),
                ["/restart-device", current.InstanceId], TimeSpan.FromSeconds(15), token, outputEncoding).ConfigureAwait(false);
        }
        else
        {
            log.Write("网卡当前未启用 DHCP，取消续租");
            return false;
        }
        log.Write($"{Label(action)}命令退出码 {result.ExitCode}：{result.Output}");
        return result.Success;
    }

    public static async Task<bool> ChangeAsync(Snapshot snapshot, UsbMode desired, Adb adb, DiagnosticLog log, CancellationToken token)
    {
        if (snapshot.Device?.Ready != true || !UsbInventory.Read().Phones.Any(phone => Monitor.Same(phone.Serial, snapshot.Serial)))
        {
            log.Write("目标 USB 手机或 ADB 授权未确认，未发送共享命令");
            return false;
        }

        var serial = snapshot.Device.Serial;
        var intended = desired == UsbMode.Off ? "关闭共享" : $"开启 {desired.ToString().ToUpperInvariant()} 共享";
        var result = await adb.SetAsync(serial, desired, token).ConfigureAwait(false);
        log.Write($"{intended}命令退出码 {result.ExitCode}{(result.Output.Length == 0 ? "" : $"：{result.Output}")}，等待 USB 重枚举");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), deadline.Token).ConfigureAwait(false);
                var inventory = UsbInventory.Read();
                if (!inventory.Phones.Any(phone => Monitor.Same(phone.Serial, serial)))
                    continue;
                var (devices, _) = await adb.ListAsync(deadline.Token).ConfigureAwait(false);
                if (!devices.Any(device => Monitor.Same(device.Serial, serial) && device.Ready))
                    continue;
                var phone = await adb.ReadAsync(serial, deadline.Token).ConfigureAwait(false);
                var adapters = inventory.Adapters.Where(adapter => Monitor.Same(adapter.Serial, serial)).ToArray();
                if (desired == UsbMode.Off ? phone.Mode == UsbMode.Off && adapters.Length == 0 :
                    phone.Mode == desired && (phone.Tethered == true ||
                        phone.Tethered == null && adapters.Length == 1 && adapters[0] is { Address: not null, Gateway: not null }))
                {
                    log.Write($"{intended}已验证，USB 状态={phone.State}，Android 共享服务={phone.Tethered?.ToString() ?? "未知"}");
                    return true;
                }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            log.Write($"{intended}超时，未确认结果。请检查手机上的 USB 网络共享与 USB 调试授权。");
            return false;
        }
    }

    public static string Label(RecoveryAction action) => action switch
    {
        RecoveryAction.Enable => "开启共享",
        RecoveryAction.Renew => "续租目标网卡 DHCP",
        RecoveryAction.Restart => "重启目标 USB 网卡",
        RecoveryAction.Reconnect => "重新建立 USB 共享",
        _ => "检查"
    };

    public static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
