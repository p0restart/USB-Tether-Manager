# USB Tether Manager

USB Tether Manager 是免费的 Windows 11 x64 USB 网络共享管理工具。手机继续使用 Android 原生 USB 网络共享，Windows 继续通过系统的 RNDIS 或 NCM 网卡联网。程序负责探测、诊断和恢复，用户流量由系统直接传输。

## 快速开始

1. 解压便携版，运行 **UsbTetherManager.exe**。自包含版本已带 .NET 10 运行时，双击即可启动。
2. 手机通过支持数据传输的 USB 线连接电脑。在开发者选项中启用 USB 调试，解锁手机并确认电脑的调试授权。若 Windows 已能识别手机或共享网卡，可先沿用现有驱动。
3. 如 ADB 未找到，从 Google 下载官方 **SDK Platform-Tools for Windows**。保留解压后的整套文件，可在程序的 **设置** 中选择 `adb.exe`，也可将 `platform-tools` 文件夹放到程序旁边，或使用 PATH 中的官方 ADB。[Google SDK Platform-Tools](https://developer.android.com/tools/releases/platform-tools)
4. 确认目标手机后点击 **开启共享**。Redmi K30S Ultra 选择默认 RNDIS。等到 USB 网卡获得 IP，并查看公网和 DNS 的检查结果。ADB 暂时重连是 USB 模式切换时的正常现象。
5. 需要自动维护时，打开主窗口的 **自动恢复** 开关并确认。点击 **断开共享** 会同时暂停自动恢复。窗口右上角关闭默认收起到托盘，托盘菜单的 **退出** 会保留手机当前共享状态。

多个手机接入时从下拉框选定目标。程序记住目标序列号，等待同一设备重新接入。某些机型的 ADB 序列号和 Windows USB 设备树无法对应，遇到此情况可在手机上手动控制共享。

主窗口直接完整展示设备状态卡、速率与统计卡、自动恢复开关、**连接详情**（含 IP、网关、ADB 状态、最近故障与 **手动恢复**）以及加宽后的 **运行日志**（无需滚动即可同时查看前后多条完整记录）。后台定时监测不会锁定或闪烁主操作按钮，任务栏与托盘图标会按当前连接状态切换颜色（绿=联网正常，红=连接异常，橙=待授权/待确认，蓝=切换中，灰=共享关闭）。

## 监控和恢复

- 默认每 5 秒检查 USB、ADB、Android 共享服务和网卡。分别探测 4 个公网 IPv4 TCP 端点（443 或 53 端口），并向 USB 网卡的 DNS 服务器查询两个域名。界面显示手机网关的 ICMP 结果和 USB 网卡流量速率。
- 连续 3 次失败后才进行自动恢复。默认冷却 30 秒。一次故障最多 3 次自动恢复，每 10 分钟也最多 3 次。断线或状态不明时，程序等待或记录。公网和 DNS 单独异常时，程序保留网卡现状。
- 可在设置中明确授权高级恢复。Windows 网卡动作需要以管理员身份启动程序。DHCP 续租只作用于目标网卡已有的 DHCP 设置。重新启动网卡与重建 USB 共享都可能短时中断该 USB 网络。
- **立即诊断** 会写入完整状态和最近 3 分钟的相关 Windows System 事件。本地日志按条数和容量双阈值滚动（最多 3 份，单份 ≤ 256 KB 或 1000 条，总计 ≤ 768 KB），超过 7 天的旧日志会定期自动清理；界面保留最近 200 条并支持一键 **清空日志**。**打开历史日志** 可查看原始文件，**导出诊断 ZIP** 打包当前保留的日志。日志可能含设备序列号、IP 地址和系统事件细节，分享前请检查。
- 配置、累计统计和历史日志保存在 `%LOCALAPPDATA%\UsbTetherManager`。可在设置中选择登录 Windows 后自动启动到托盘。移动程序后，重新勾选并保存开机启动位置。

## 自行构建

源码位于 `src/UsbTetherManager`，验证程序位于 `checks`。使用 Microsoft .NET 10 x64 SDK，无需完整 Visual Studio。[Microsoft .NET 10 下载](https://dotnet.microsoft.com/download/dotnet/10.0)

```powershell
dotnet run --project .\checks\UsbTetherManager.Checks.csproj -c Release
dotnet publish .\src\UsbTetherManager\UsbTetherManager.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o .\artifacts\win-x64
```

便携 ZIP 不含 ADB。运行时许可和第三方声明随 ZIP 提供。实机结果见 `TEST-RESULTS.md`。[Microsoft .NET Windows 许可说明](https://github.com/dotnet/core/blob/main/license-information-windows.md)
