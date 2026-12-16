# Soso’ Network Tools

Windows x64 上的 WinUI 3 网络排障与设备调试工具。

## 下载与运行

从 [GitHub Releases](../../releases) 下载 `Soso-Network-Tools.exe` 后直接运行。它是自包含 GUI 程序，无需另装 Python、.NET 或 Windows App SDK。程序以管理员身份运行；从普通权限启动时，Windows 会请求 UAC 确认。公开版使用 Windows 系统字体。

## 功能

- **IPv4 网段扫描**：默认扫描所选网卡的子网。跨子网扫描默认关闭，启用后可输入 `/16` 至 `/32` 的目标网段，依赖 Windows 现有路由。设备类型按常见开放 TCP 端口推测，界面会给出判断依据；ICMP 过滤可能导致漏报。
- **TCP 工具**：测试单端口连通性，或扫描自定义的 `1–65535` TCP 端口范围。
- **路由追踪**：逐跳显示 ICMP 探测结果；过滤或限速可能造成超时。
- **DHCP 服务**：绑定指定接口，配置地址池、网关、DNS 和租期，并查看运行期间的租约。仅在隔离或受控网络使用，确保没有其他 DHCP 服务器。
- **网络方案**：按网卡保存 DHCP 或静态 IPv4 方案，支持网关、DNS 和多个同时生效的 IPv4 地址。可直接增删手动地址、恢复上次备份，并查看本机中文操作日志。切换网卡设置可能暂时中断连接。

仅扫描你获准管理的网络和设备。

## 从源码构建

在 Windows 上准备 PowerShell 7.3+、.NET 10 SDK、Visual Studio C++ 桌面开发工具及 Windows SDK，然后从仓库根目录运行：

```powershell
pwsh -File .\Build-WinUI.ps1
```

脚本生成 `Soso-Network-Tools.exe`。`winui/` 包含界面和网络方案，`native/Lantern.Native/` 包含 Native AOT 网络组件，`packager/` 包含自解压 GUI 启动器，`wpf/NativeBridge.cs` 是当前界面沿用的互操作桥接代码。方案、备份和日志保存在本机 `%LOCALAPPDATA%\Soso Network Tools`。

## English

A native WinUI 3 desktop toolkit for Windows x64: IPv4 subnet discovery, heuristic device identification, TCP connectivity checks and port scanning, ICMP route tracing, an interface-bound DHCP server, and per-adapter DHCP/static IPv4 profiles with multiple addresses, restore, and local activity logs. The self-contained GUI executable requires administrator privileges. Run the DHCP server only on an isolated or controlled network.

## 许可证 / License

项目源码采用 [MIT](LICENSE)。随程序分发的第三方运行库仍遵循各自的许可证。
