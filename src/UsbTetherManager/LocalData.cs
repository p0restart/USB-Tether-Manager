using Microsoft.Win32;
using System.Diagnostics.Eventing.Reader;
using System.IO.Compression;
using System.Text.Json;

namespace UsbTetherManager;

internal sealed record Settings
{
    public string AdbPath { get; init; } = "";
    public string TargetSerial { get; init; } = "";
    public bool AutoRecover { get; init; }
    public bool AdvancedRecovery { get; init; }
    public bool CloseToTray { get; init; } = true;
    public int IntervalSeconds { get; init; } = 5;
    public int CooldownSeconds { get; init; } = 30;
    public UsbMode Mode { get; init; } = UsbMode.Rndis;
}

internal sealed record Totals(int Outages = 0, int Recoveries = 0, string LastReason = "—");

internal static class LocalData
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "UsbTetherManager";
    public static string Folder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "UsbTetherManager");

    public static Settings ReadSettings()
    {
        var settings = Load("settings.json", new Settings());
        return settings with
        {
            AdbPath = settings.AdbPath ?? "",
            TargetSerial = settings.TargetSerial ?? "",
            IntervalSeconds = Math.Clamp(settings.IntervalSeconds, 5, 60),
            CooldownSeconds = Math.Clamp(settings.CooldownSeconds, 15, 300),
            Mode = settings.Mode == UsbMode.Ncm ? UsbMode.Ncm : UsbMode.Rndis
        };
    }

    public static T Load<T>(string name, T fallback) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(Folder, name))) ?? fallback; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return fallback; }
    }

    public static void Save<T>(string name, T data)
    {
        Directory.CreateDirectory(Folder);
        var destination = Path.Combine(Folder, name);
        var temporary = destination + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, destination, true);
    }

    public static string StartupCommand => $"\"{Application.ExecutablePath}\" --tray";

    public static bool IsStartupEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return string.Equals(key?.GetValue(RunName) as string, StartupCommand, StringComparison.OrdinalIgnoreCase);
    }

    public static void SetStartup(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
            key.SetValue(RunName, StartupCommand);
        else
            key.DeleteValue(RunName, false);
    }
}

internal sealed class DiagnosticLog(string folder)
{
    private const int MaxFiles = 5;
    private const int MaxBytes = 1024 * 1024;
    private readonly object gate = new();
    public event Action<string>? Line;

    public void Write(string message)
    {
        var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}  {message.Replace("\r", " ").Replace("\n", " ")}";
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(folder);
                var current = FileFor(0);
                if (File.Exists(current) && new FileInfo(current).Length >= MaxBytes)
                {
                    for (var i = MaxFiles - 1; i > 0; i--)
                    {
                        if (File.Exists(FileFor(i - 1)))
                            File.Move(FileFor(i - 1), FileFor(i), true);
                    }
                }
                File.AppendAllText(current, line + Environment.NewLine);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                line += $"  [日志写入失败：{ex.Message}]";
            }
        }
        Line?.Invoke(line);
    }

    private string FileFor(int number) => Path.Combine(folder, $"diagnostic-{number}.log");

    public void Export(string output)
    {
        lock (gate)
        {
            var temporary = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var zip = ZipFile.Open(temporary, ZipArchiveMode.Create))
                {
                    for (var i = 0; i < MaxFiles; i++)
                    {
                        var file = FileFor(i);
                        if (File.Exists(file))
                            zip.CreateEntryFromFile(file, Path.GetFileName(file));
                    }
                }
                File.Move(temporary, output, true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }

    public void WriteWindowsEvents()
    {
        const string filter = "*[System[TimeCreated[timediff(@SystemTime) <= 180000] and " +
            "(Provider[@Name='Microsoft-Windows-Kernel-PnP'] or Provider[@Name='Microsoft-Windows-UserPnp'] " +
            "or Provider[@Name='Microsoft-Windows-NDIS'] or Provider[@Name='NDIS'] " +
            "or Provider[@Name='Microsoft-Windows-USB-USBHUB3'] or Provider[@Name='Microsoft-Windows-USB-UCX'] " +
            "or Provider[@Name='Microsoft-Windows-DriverFrameworks-UserMode'])]]";
        try
        {
            using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, filter) { ReverseDirection = true });
            var count = 0;
            for (; count < 12; count++)
            {
                using var item = reader.ReadEvent(TimeSpan.FromMilliseconds(500));
                if (item == null)
                    break;
                var data = string.Join(" | ", item.Properties.Select(prop => prop.Value?.ToString()).Where(value => !string.IsNullOrEmpty(value)));
                Write($"Windows 同时间段事件：{item.TimeCreated:yyyy-MM-dd HH:mm:ss} {item.ProviderName} ID={item.Id} {data[..Math.Min(400, data.Length)]}");
            }
            if (count == 0)
                Write("最近 3 分钟的 System 日志未读取到所筛选的 USB、PnP 或 NDIS 事件");
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or
            System.Security.SecurityException or TimeoutException)
        {
            Write($"Windows System 事件读取失败：{ex.Message}");
        }
    }
}
