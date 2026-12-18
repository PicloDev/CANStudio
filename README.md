# CANStudio

Windows CAN 总线调试工具，支持 Ginkgo、虚拟总线、报文记录与命令行自动化。

[![Windows](https://img.shields.io/badge/Windows-x64-0078D4)](https://github.com/yuany3566-oss/CANStudio/releases/latest) ![C#](https://img.shields.io/badge/C%23-NET_8-3949ab) [![Release](https://img.shields.io/github/v/release/yuany3566-oss/CANStudio)](https://github.com/yuany3566-oss/CANStudio/releases/latest)

**[下载 Windows 版](https://github.com/yuany3566-oss/CANStudio/releases/latest/download/CANStudio-win-x64.zip)** · [版本记录](https://github.com/yuany3566-oss/CANStudio/releases) · [反馈问题](https://github.com/yuany3566-oss/CANStudio/issues) · [参与开发](CONTRIBUTING.md)

## 安装

下载 `CANStudio-win-x64.zip`，GitHub 自动生成的 Source code 压缩包仅供源码开发。解压后双击 `start-canstudio.cmd`。桌面端和驱动进程使用 x86，命令行使用 x64，保留 `publish` 下的目录结构。

可用 PowerShell 执行 `Get-FileHash .\CANStudio-win-x64.zip -Algorithm SHA256`，与同一版本的 `SHA256SUMS.txt` 核对。

## 第一次使用

1. 先选择 **仿真设备（Simulation）**，连接虚拟通道并启动接收。无需接入硬件。
2. 在报文列表中观察 ID 和数据变化。使用高级发送列表可保存一组帧并通过 TXT 交换，采集结果可导出为 CSV。
3. 使用真实适配器时，先安装 Ginkgo USB 驱动。将厂商提供的 x86 `Ginkgo_Driver.dll` 和 `libusb0.dll` 放入 `publish/win-x86/driver-host/drivers/`，再核对通道和总线波特率。发布包不附带这两个文件。

## 自动化示例

启动桌面端后，在解压目录打开 PowerShell 7。

```powershell
./canstudio-cli.cmd status
./canstudio-cli.cmd frames --count 20
./canstudio-cli.cmd export --path "$PWD\capture.csv"
```

`status` 查看当前驱动与连接状态。命令行与图形界面共享会话，若报连接失败，请先启动桌面端。TX 记录只能说明本机提交了发送请求。

本地接口使用运行时令牌。请勿共享 `endpoint.json`，也不要将接口转发到公网。

## 从源码构建

安装 .NET 8 SDK 和 PowerShell 7。`src/CanStudio.App` 包含 WPF 界面和本地 API，`CanStudio.DriverHost` 隔离厂商驱动，`CanStudio.Cli` 负责命令行。

```powershell
./build.ps1
dotnet run --project tests/CanStudio.CoreTests -c Release
```

核心测试验证高级列表的 TXT 导入导出。`tests/CanStudio.GinkgoContender` 是硬件占用测试工具，请在独立测试环境使用。

## 相关工具

- [BLEStudio](https://github.com/yuany3566-oss/BLEStudio) — Windows 低功耗蓝牙调试工具，支持 GATT 浏览、通知订阅、数据收发与周期任务
- [JlinkWatch](https://github.com/yuany3566-oss/JlinkWatch) — 通过 J-Link 观察嵌入式变量、波形、内存与外设寄存器，支持 Keil 联动

## 依赖与许可

桌面端依赖 [.NET 8](https://github.com/dotnet/runtime) 和 [WPF](https://github.com/dotnet/wpf)。第三方组件沿用各自的许可。项目当前未另行指定开源许可证。
