namespace UsbTetherManager;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        // The port and phone should have one manager per signed-in session.
        using var instance = new Mutex(true, @"Local\UsbTetherManager.JinUsbTools", out var owner);
        if (!owner)
        {
            if (!args.Contains("--tray"))
                MessageBox.Show("USB Tether Manager 已在运行。请在系统托盘打开。", "USB Tether Manager",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var form = new MainForm(args.Contains("--tray"));
        Application.Run(form);
    }
}
