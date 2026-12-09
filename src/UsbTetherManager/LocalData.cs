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

internal sealed class DiagnosticLog
{
    public const int DefaultMaxFiles = 3;
    public const int DefaultMaxBytes = 256 * 1024;
    public const int DefaultMaxLinesPerFile = 1000;
    public static readonly TimeSpan DefaultMaxAge = TimeSpan.FromDays(7);
    public static readonly TimeSpan PruneInterval = TimeSpan.FromHours(1);

    private readonly string folder;
    private readonly int maxFiles;
    private readonly int maxBytes;
    private readonly int maxLinesPerFile;
    private readonly TimeSpan maxAge;
    private readonly object gate = new();
    private int currentLines = -1;
    private DateTimeOffset lastPruneAt = DateTimeOffset.MinValue;
    public event Action<string>? Line;

    public DiagnosticLog(string folder, int maxFiles = DefaultMaxFiles, int maxBytes = DefaultMaxBytes,
        int maxLinesPerFile = DefaultMaxLinesPerFile, TimeSpan? maxAge = null)
    {
        this.folder = folder;
        this.maxFiles = Math.Max(1, maxFiles);
        this.maxBytes = Math.Max(4 * 1024, maxBytes);
        this.maxLinesPerFile = Math.Max(20, maxLinesPerFile);
        this.maxAge = maxAge ?? DefaultMaxAge;
        Prune();
    }

    public int MaxTotalKilobytes => maxFiles * maxBytes / 1024;
    public int RetentionDays => Math.Max(1, (int)Math.Ceiling(maxAge.TotalDays));

    public void Write(string message) => WriteAt(message, DateTimeOffset.Now);

    internal void WriteAt(string message, DateTimeOffset now)
    {
        var line = $"{now:yyyy-MM-dd HH:mm:ss zzz}  {message.Replace("\r", " ").Replace("\n", " ")}";
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(folder);
                if (now - lastPruneAt >= PruneInterval)
                    PruneLocked(now);
                var current = FileFor(0);
                if (File.Exists(current))
                {
                    if (currentLines < 0)
                        currentLines = CountLines(current);
                    var info = new FileInfo(current);
                    if (info.Length >= maxBytes || currentLines >= maxLinesPerFile)
                    {
                        RotateLocked();
                        PruneLocked(now);
                    }
                }
                else
                {
                    currentLines = 0;
                }
                File.AppendAllText(current, line + Environment.NewLine);
                currentLines++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                line += $"  [日志写入失败：{ex.Message}]";
            }
        }
        Line?.Invoke(line);
    }

    public void Prune(DateTimeOffset? now = null)
    {
        lock (gate)
        {
            try { PruneLocked(now ?? DateTimeOffset.Now); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            try
            {
                if (Directory.Exists(folder))
                {
                    foreach (var file in Directory.EnumerateFiles(folder, "diagnostic-*.log"))
                        File.Delete(file);
                }
                currentLines = 0;
                lastPruneAt = DateTimeOffset.Now;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private void RotateLocked()
    {
        for (var i = maxFiles - 1; i > 0; i--)
        {
            var previous = FileFor(i - 1);
            if (File.Exists(previous))
                File.Move(previous, FileFor(i), true);
        }
        if (maxFiles == 1 && File.Exists(FileFor(0)))
            File.Delete(FileFor(0));
        currentLines = 0;
    }

    private void PruneLocked(DateTimeOffset now)
    {
        lastPruneAt = now;
        if (!Directory.Exists(folder))
            return;
        var cutoff = now.UtcDateTime - maxAge;
        foreach (var file in Directory.EnumerateFiles(folder, "diagnostic-*.log"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            var suffix = name["diagnostic-".Length..];
            var expired = File.GetLastWriteTimeUtc(file) < cutoff;
            var outOfRange = !int.TryParse(suffix, out var index) || index < 0 || index >= maxFiles;
            if (outOfRange || expired)
            {
                try
                {
                    File.Delete(file);
                    if (index == 0)
                        currentLines = 0;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static int CountLines(string path)
    {
        var count = 0;
        using var reader = new StreamReader(path);
        while (reader.ReadLine() != null)
            count++;
        return count;
    }

    private string FileFor(int number) => Path.Combine(folder, $"diagnostic-{number}.log");

    public void Export(string output)
    {
        lock (gate)
        {
            PruneLocked(DateTimeOffset.Now);
            var temporary = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var zip = ZipFile.Open(temporary, ZipArchiveMode.Create))
                {
                    for (var i = 0; i < maxFiles; i++)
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
