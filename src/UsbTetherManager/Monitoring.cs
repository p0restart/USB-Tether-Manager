using System.Net.NetworkInformation;

namespace UsbTetherManager;

internal enum Fault { None, NoDevice, TargetRequired, UsbUnknown, AdbUnavailable, ShareOff, ServiceOff,
    AdapterMissing, AdapterDown, NoAddress, NoPublic, Dns, Unknown }

internal sealed record Target(string Serial, string Label)
{
    public override string ToString() => Label;
}

internal sealed record Snapshot(Target[] Targets, string Serial, UsbPhone? Usb, AdbDevice? Device, PhoneInfo? Phone,
    UsbAdapter? Adapter, ProbeResult? Probe, Fault Fault, string Reason, string Note)
{
    public bool Healthy => Fault == Fault.None;
    public string Summary => $"USB={Usb?.InstanceId ?? "未匹配"}；ADB={Device?.State ?? "不可用"}；" +
        $"共享 svc={Phone?.Functions ?? "—"} / sys.usb.state={Phone?.State ?? "—"} / Android 服务={Phone?.Tethered}；" +
        $"网卡={Adapter?.Description ?? "未匹配"} {Adapter?.Id} {Adapter?.InstanceId} {Adapter?.Status}；" +
        $"IPv4={Adapter?.Address}；默认网关={Adapter?.Gateway}；{Probe?.Details}；{Reason}；{Note}";
}

internal static class Monitor
{
    public static async Task<Snapshot> ReadAsync(Adb adb, string selected, CancellationToken token)
    {
        var usbTask = Task.Run(UsbInventory.Read, token);
        var adbTask = adb.ListAsync(token);
        var usb = await usbTask.ConfigureAwait(false);
        var (devices, adbError) = await adbTask.ConfigureAwait(false);
        var targets = usb.Phones.Select(phone =>
        {
            var model = devices.FirstOrDefault(device => Same(device.Serial, phone.Serial))?.Model;
            return new Target(phone.Serial, $"{phone.Name}{(string.IsNullOrEmpty(model) ? "" : $" · {model}")} · {phone.Serial}");
        }).OrderBy(item => item.Label).ToArray();
        var serial = selected.Length == 0 && targets.Length == 1 ? targets[0].Serial : selected;
        var physical = usb.Phones.FirstOrDefault(item => Same(item.Serial, serial));
        var device = physical == null ? null : devices.FirstOrDefault(item => Same(item.Serial, serial));
        var adapters = usb.Adapters.Where(adapter => physical != null && Same(adapter.Serial, serial)).ToArray();
        var match = adapters.Length == 1 ? adapters[0] : null;
        var note = string.Join("；", new[] { usb.Error, adbError, adapters.Length > 1 ? "该手机有多个 RNDIS/NCM 网卡，未选择网卡" : "" }
            .Where(part => part.Length != 0));
        var phoneTask = device?.Ready == true ? adb.ReadAsync(device.Serial, token) : null;
        var probeTask = match is { Status: OperationalStatus.Up, Address: not null, Gateway: not null, Index: > 0 }
            ? NetworkProbe.RunAsync(match, token) : null;
        var phone = phoneTask == null ? null : await phoneTask.ConfigureAwait(false);
        var probe = probeTask == null ? null : await probeTask.ConfigureAwait(false);
        var (fault, reason) = Diagnose(usb.Error, targets.Length, serial, physical, phone, device, adapters.Length, match, probe);
        return new(targets, serial, physical, device, phone, match, probe, fault, reason, note);
    }

    internal static (Fault, string) Diagnose(string usbError, int targetCount, string serial, UsbPhone? physical,
        PhoneInfo? phone, AdbDevice? device, int adapterCount, UsbAdapter? adapter, ProbeResult? probe)
    {
        if (usbError.Length != 0)
            return (Fault.UsbUnknown, "未知：Windows USB 枚举失败");
        if (serial.Length == 0 && targetCount > 1)
            return (Fault.TargetRequired, "检测到多台手机，请明确选择目标");
        if (physical == null)
            return (Fault.NoDevice, "等待目标 USB 手机接入");
        if (probe is { PublicReachable: > 0, Dns: true })
            return (Fault.None, "USB 公网及 DNS 探测通过");
        if (adapterCount > 1)
            return (Fault.Unknown, "未知：同一手机出现多个共享网卡");
        if (phone?.Mode == UsbMode.Off)
            return (Fault.ShareOff, "手机 USB 共享功能已关闭");
        if (phone is { Mode: UsbMode.Rndis or UsbMode.Ncm, Tethered: false })
            return (Fault.ServiceOff, "USB 模式已打开，Android 共享服务未启动");
        if (adapter == null)
            return device?.Ready != true
                ? (Fault.AdbUnavailable, "检测到 USB 手机，ADB 不可用且共享网卡未出现")
                : phone is { Mode: UsbMode.Rndis or UsbMode.Ncm }
                    ? (Fault.AdapterMissing, "手机处于共享 USB 模式，Windows 未出现匹配网卡")
                    : (Fault.Unknown, "未知：USB 模式未确认");
        if (adapter.Status != OperationalStatus.Up)
            return (Fault.AdapterDown, "已匹配的 USB 共享网卡未就绪");
        if (adapter.Address == null || adapter.Gateway == null || adapter.Index <= 0)
            return (Fault.NoAddress, "共享网卡缺少可用 IPv4 地址或默认网关");
        if (probe is { PublicReachable: > 0 })
            return (Fault.Dns, probe.Dns == null ? "USB 公网可达，网卡无可测 IPv4 DNS 服务器" : "USB 公网可达，DNS 探测失败");
        if (probe is { Gateway: true })
            return (Fault.NoPublic, "手机网关已响应，所有公网目标探测失败，原因未知");
        return (Fault.Unknown, "未知：手机网关及公网探测均未通过");
    }

    public static bool Same(string left, string right) => left.Equals(right, StringComparison.OrdinalIgnoreCase);
}

internal enum RecoveryAction { None, Enable, Renew, Restart, Reconnect }

internal sealed class RecoveryBudget
{
    private readonly Queue<DateTimeOffset> recentAttempts = new();
    private int failures;
    private Fault lastFault;
    private string serial = "";
    private int healthySamples;
    private bool detached;
    private int attempts;
    private DateTimeOffset nextAttempt;
    private readonly HashSet<RecoveryAction> performed = [];

    public string Status { get; private set; } = "";
    public bool Confirmed => failures >= 3;
    public DateTimeOffset? FirstFailure { get; private set; }

    public RecoveryAction Observe(Snapshot state, Settings settings, DateTimeOffset now)
    {
        if (state.Serial.Length != 0 && !Monitor.Same(serial, state.Serial))
        {
            serial = state.Serial;
            ResetIncident();
            lastFault = Fault.None;
            FirstFailure = null;
            failures = 0;
        }
        if (state.Healthy)
        {
            failures = 0;
            FirstFailure = null;
            lastFault = Fault.None;
            if (++healthySamples >= 2)
                ResetIncident();
            Status = "";
            return RecoveryAction.None;
        }

        healthySamples = 0;
        if (state.Fault == Fault.NoDevice)
            detached = true;
        else if (state.Usb != null && detached)
        {
            ResetIncident();
            failures = 0;
            lastFault = Fault.None;
        }
        if (failures == 0)
            FirstFailure = now;
        failures = Math.Min(3, failures + 1);
        var sameFault = state.Fault == lastFault;
        lastFault = state.Fault;
        Status = failures < 3 ? $"等待连续采样（{failures}/3）" : "";
        if (!settings.AutoRecover || state.Usb == null || failures < 3 || !sameFault)
            return RecoveryAction.None;

        var action = Choose(state, settings);
        if (action == RecoveryAction.None)
        {
            Status = "记录并等待状态变化";
            return action;
        }
        while (recentAttempts.TryPeek(out var time) && now - time >= TimeSpan.FromMinutes(10))
            recentAttempts.Dequeue();
        if (attempts >= 3 || recentAttempts.Count >= 3)
        {
            Status = "已达到重试上限";
            return RecoveryAction.None;
        }
        if (now < nextAttempt)
        {
            Status = $"恢复冷却中（{Math.Ceiling((nextAttempt - now).TotalSeconds)} 秒）";
            return RecoveryAction.None;
        }
        attempts++;
        recentAttempts.Enqueue(now);
        performed.Add(action);
        nextAttempt = now.AddSeconds(settings.CooldownSeconds);
        Status = $"自动尝试 {attempts}/3";
        return action;
    }

    public RecoveryAction Choose(Snapshot state, Settings settings, bool manual = false)
    {
        var usableAdb = state.Device?.Ready == true;
        if (usableAdb && state.Fault == Fault.ShareOff)
            return RecoveryAction.Enable;
        if (settings.AdvancedRecovery && state.Adapter != null)
        {
            if (state.Fault == Fault.NoAddress && state.Adapter.Dhcp && (manual || !performed.Contains(RecoveryAction.Renew)))
                return RecoveryAction.Renew;
            if (state.Fault is Fault.NoAddress or Fault.AdapterDown && (manual || !performed.Contains(RecoveryAction.Restart)))
                return RecoveryAction.Restart;
        }
        if (settings.AdvancedRecovery && usableAdb && state.Phone is { Mode: UsbMode.Rndis or UsbMode.Ncm } &&
            state.Fault is Fault.AdapterMissing or Fault.AdapterDown or Fault.NoAddress or Fault.ServiceOff)
            return RecoveryAction.Reconnect;
        return RecoveryAction.None;
    }

    private void ResetIncident()
    {
        attempts = 0;
        performed.Clear();
        detached = false;
    }
}
