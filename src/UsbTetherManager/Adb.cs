using System.Text.RegularExpressions;

namespace UsbTetherManager;

internal sealed record AdbDevice(string Serial, string State, string Model)
{
    public bool Ready => State == "device";
}

internal enum UsbMode { Unknown, Off, Rndis, Ncm }
internal sealed record PhoneInfo(UsbMode Mode, bool? Tethered, string Functions, string State, string Name,
    string Miui, string Android, string Error);

internal sealed class Adb(string executable)
{
    public static string Find(string configured = "")
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return File.Exists(configured) && Path.GetFileName(configured).Equals("adb.exe", StringComparison.OrdinalIgnoreCase)
                ? Path.GetFullPath(configured) : "";
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);
        return new[] { Path.Combine(AppContext.BaseDirectory, "platform-tools"), AppContext.BaseDirectory }
            .Concat(folders.Select(path => path.Trim().Trim('"')).Where(Path.IsPathFullyQualified))
            .Select(path => Path.Combine(path, "adb.exe")).FirstOrDefault(File.Exists) ?? "";
    }

    public async Task<(AdbDevice[] Devices, string Error)> ListAsync(CancellationToken token)
    {
        if (executable.Length == 0)
            return ([], "找不到官方 adb.exe，请在设置中选择路径");
        var result = await RunAsync(["devices", "-l"], token).ConfigureAwait(false);
        return result.Success ? (ParseDevices(result.Output), "") : ([], result.Output);
    }

    internal static AdbDevice[] ParseDevices(string output) => output.Split('\n')
        .Select(line => Regex.Match(line.Trim(), @"^(?<serial>\S+)\s+(?<state>device|unauthorized|offline|recovery|sideload|bootloader|no permissions)(?=\s|$)(?<details>.*)"))
        .Where(match => match.Success)
        .Select(match => new AdbDevice(match.Groups["serial"].Value, match.Groups["state"].Value,
            Regex.Match(match.Groups["details"].Value, @"(?:^|\s)model:(\S+)").Groups[1].Value.Replace('_', ' ')))
        .ToArray();

    public async Task<PhoneInfo> ReadAsync(string serial, CancellationToken token)
    {
        const string command = "echo @functions; svc usb getFunctions 2>&1; echo @state; getprop sys.usb.state; " +
            "echo @name; getprop ro.product.marketname; echo @miui; getprop ro.miui.ui.version.name; " +
            "echo @android; getprop ro.build.version.release; echo @end";
        var result = await RunAsync(["-s", serial, "shell", command], token).ConfigureAwait(false);
        var info = ParsePhone(result);
        if (info.Mode is not (UsbMode.Rndis or UsbMode.Ncm))
            return info;

        // The USB function can be active before Android starts its tethering service and DHCP.
        var service = await RunAsync(["-s", serial, "shell",
            "dumpsys -t 2 tethering | grep -E 'Tether state:|TetheredState|AvailableState|LocalOnlyState'"], token)
            .ConfigureAwait(false);
        return info with { Tethered = ParseService(service), Error = service.Success ? info.Error : "共享服务状态未确认" };
    }

    internal static bool? ParseService(CommandResult service)
    {
        if (!service.Success || !service.Output.Contains("Tether state:", StringComparison.Ordinal))
            return null;
        return Regex.IsMatch(service.Output, @"(?im)^\s*(rndis|ncm|usb)\d*\s+-\s+TetheredState\b");
    }

    internal static PhoneInfo ParsePhone(CommandResult result)
    {
        var sections = new Dictionary<string, string>(StringComparer.Ordinal);
        string? key = null;
        foreach (var line in result.Output.Replace("\r", "").Split('\n'))
        {
            if (line.StartsWith('@'))
                key = line;
            else if (key != null && line.Length > 0)
                sections[key] = (sections.GetValueOrDefault(key, "") + " " + line).Trim();
        }

        var functions = sections.GetValueOrDefault("@functions", "");
        var state = sections.GetValueOrDefault("@state", "");
        var applied = ParseMode(state);
        var requested = ParseMode(functions);
        var mode = UsbMode.Unknown;
        if (result.Success)
        {
            mode = applied == UsbMode.Unknown ? requested : applied;
            if (applied != UsbMode.Unknown && requested != UsbMode.Unknown && applied != requested)
                mode = UsbMode.Unknown;
        }
        var error = result.Success ? "" : result.Output;
        if (mode == UsbMode.Unknown && error.Length == 0)
            error = "USB 模式未确认";
        return new(mode, null, functions, state, sections.GetValueOrDefault("@name", ""),
            sections.GetValueOrDefault("@miui", ""), sections.GetValueOrDefault("@android", ""), error);
    }

    private static UsbMode ParseMode(string value)
    {
        var functions = value.ToLowerInvariant().Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (!functions.All(function => function is "rndis" or "ncm" or "adb" or "none" or "mtp" or "ptp" or
                "midi" or "accessory" or "audio_source" or "uvc" or "charging" or "diag" or "serial"))
            return UsbMode.Unknown;
        if (functions.Contains("rndis")) return UsbMode.Rndis;
        if (functions.Contains("ncm")) return UsbMode.Ncm;
        return functions.Length > 0 ? UsbMode.Off : UsbMode.Unknown;
    }

    public async Task<CommandResult> SetAsync(string serial, UsbMode mode, CancellationToken token)
    {
        var arguments = new List<string> { "-s", serial, "shell", "svc", "usb", "setFunctions" };
        if (mode != UsbMode.Off)
            arguments.Add(mode == UsbMode.Ncm ? "ncm" : "rndis");
        var result = await RunAsync(arguments, token).ConfigureAwait(false);
        if (result.Success && Regex.IsMatch(result.Output, "exception|denied|failed|error|usage:|not supported",
                RegexOptions.IgnoreCase))
            return result with { ExitCode = -1 };
        return result;
    }

    private Task<CommandResult> RunAsync(IEnumerable<string> arguments, CancellationToken token) =>
        ProcessRunner.RunAsync(executable, arguments, TimeSpan.FromSeconds(4), token);
}
