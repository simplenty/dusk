# Dusk

[![Build](https://github.com/simplenty/dusk/actions/workflows/build.yml/badge.svg)](https://github.com/simplenty/dusk/actions/workflows/build.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![Platform: Windows x64](https://img.shields.io/badge/Platform-Windows%2010%2B-x64-blue.svg)](https://github.com/simplenty/dusk)

Dusk 是一个轻量的 Windows 桌面应用，由常驻后台代理和按需启动的 WinUI 3 托盘菜单、设置界面组成，根据日出日落时间自动切换壁纸和系统深浅色。后台代理通过托盘菜单快速切换模式，并提供可选的固定坐标与固定时间模式。

## 功能

- 根据本机时间、坐标和日出日落计算自动切换外观
- 分别设置白天与夜晚壁纸，支持 JPG、PNG 和 BMP
- 自动切换 Windows 系统浅色/深色主题
- 支持系统定位、固定坐标和固定时间
- 支持日出、日落时间偏移
- 可为浅色和深色模式分别选择白色或黑色指针，并调整指针大小
- 托盘菜单可切换自动、固定浅色和固定深色模式
- 可选开机启动；安装与卸载均不需要管理员权限

## 截图

### 设置

![Dusk 设置窗口](docs/settings-overview.png)

### 托盘菜单

![Dusk 托盘菜单](docs/tray-menu.png)

## 运行要求

- Windows 10 版本 1809 或更高版本，x64
- 便携式构建需要 [.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)（Desktop Runtime 亦可）
- 便携式构建需要 [Windows App Runtime 1.8](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads)
- 使用系统定位时，需要开启 Windows 定位权限

Dusk 是未打包（unpackaged）应用，不是 MSIX。当前仅发布 `win-x64` 构建。

## 从源码构建

### 开发环境

- .NET 10 SDK（由 `global.json` 选择）
- Windows 10/11 x64
- 可选：PowerShell 5.1 或更高版本，用于安装和卸载

### 构建并运行

```powershell
git clone https://github.com/simplenty/dusk.git
cd dusk

dotnet restore Dusk.slnx
dotnet build Dusk.slnx --configuration Release --no-restore
dotnet run --project src/Dusk.Agent/Dusk.Agent.csproj --configuration Release
```

开发运行会启动后台代理。右键托盘图标时按需启动 WinUI 菜单进程；选择“打开设置…”时按需启动 `Dusk.App.exe --settings`。关闭菜单或设置窗口都会退出对应的 UI 进程并释放其 WinUI 内存，后台调度继续运行。

首次启动使用安全默认值，不会立即修改壁纸或系统主题；启用自动模式或在托盘中选择固定外观后才会应用。手动测试前，请先保存不想被替换的桌面设置。

### 生成便携式构建

```powershell
dotnet publish src/Dusk.Agent/Dusk.Agent.csproj `
  --configuration Release `
  --runtime win-x64 `
  --self-contained false `
  --output artifacts/publish/win-x64 `
  --no-restore

dotnet publish src/Dusk.App/Dusk.App.csproj `
  --configuration Release `
  --runtime win-x64 `
  --self-contained false `
  --output artifacts/publish/win-x64 `
  --no-restore
```

输出目录同时包含 `Dusk.Agent.exe` 和 `Dusk.App.exe`，以及运行它们所需的程序集、WinUI 资源、依赖和许可文件。自行构建或从 CI 下载的产物未进行代码签名，Windows SmartScreen 可能显示提示。

## 安装与卸载

### 安装

在仓库根目录执行：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass `
  -File .\scripts\install.ps1 `
  -PublishDir .\artifacts\publish\win-x64
```

默认会启用开机启动。如不需要：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass `
  -File .\scripts\install.ps1 `
  -PublishDir .\artifacts\publish\win-x64 `
  -NoStartup
```

安装脚本会：

- 停止正在运行的 `Dusk.Agent` 和 `Dusk.App` 进程
- 替换 `%LOCALAPPDATA%\Dusk\App`
- 创建指向 `Dusk.Agent.exe` 的开始菜单快捷方式
- 按参数启用或禁用指向 `Dusk.Agent.exe` 的开机启动
- 在“已安装的应用”中注册卸载入口和 `Dusk.Agent.exe` 显示图标

已有用户设置和壁纸文件不会被删除。安装会先暂存并验证完整文件集，再替换安装目录；失败时回滚安装目录并保留备份，但快捷方式、启动项或卸载注册表可能已部分更新，被停止的进程也不会自动重启。只想检查发布文件、系统架构和运行时是否满足要求，可附加 `-ValidateOnly`，该模式不会安装或修改注册表。

### 卸载

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass `
  -File "$env:LOCALAPPDATA\Dusk\App\uninstall.ps1"
```

默认保留用户设置。卸载会先把当前壁纸固定为静态图片并停用 Dusk 的 Windows 幻灯片，避免继续轮播或引用已删除目录；它不会恢复安装前的原始壁纸或系统主题。如需同时删除 Dusk 的用户数据目录：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass `
  -File "$env:LOCALAPPDATA\Dusk\App\uninstall.ps1" `
  -RemoveUserData
```

## 使用说明

1. 从开始菜单或开机启动 `Dusk.Agent`。
2. 在托盘菜单中选择“打开设置…”，按需启动设置界面。
3. 在设置中选择自动、固定坐标或固定时间模式。
4. 如使用固定坐标，请输入所在地的纬度和经度；也可让 Windows 提供系统定位。
5. 分别选择白天和夜晚壁纸。支持 JPG、PNG 和 BMP。
6. 按需设置日出/日落偏移、壁纸切换、系统主题切换和鼠标指针切换。指针可选白色或黑色，并可调整大小。
7. 保存设置后，可在托盘中立即应用浅色或深色外观。

`Dusk.Agent` 启动后常驻托盘；关闭菜单或设置窗口只会退出对应的 `Dusk.App` UI 进程，不会停止后台代理。从托盘菜单选择“退出”可完全关闭 Dusk。

## 数据与隐私

Dusk 不包含账号系统、遥测或云端同步。设置、状态和诊断日志保存在 `%LOCALAPPDATA%\Dusk`（`settings.json`、`state.json`、`log.txt`），壁纸目录位于其 `Wallpapers` 子目录。系统定位由 Windows 定位服务提供，日出日落计算在本地完成。

反馈问题时，请删除日志中的个人路径、精确坐标和其他敏感信息。

## 项目结构

```text
src/
  Dusk.Agent/  轻量后台进程：单实例、原生托盘图标、计时器、调度和启动
  Dusk.App/    按需启动的 WinUI 3 托盘菜单和设置界面
  Dusk.Core/   设置与状态、日出日落计算、壁纸和主题逻辑
scripts/       当前用户的安装与卸载脚本
docs/          架构说明和经过整理的截图
.github/       CI、Issue 模板和依赖更新配置
```

更多设计说明见 [docs/architecture.md](docs/architecture.md)。

## 开发与贡献

- 构建、发布和提交约定见 [CONTRIBUTING.md](CONTRIBUTING.md)
- 版本记录见 [CHANGELOG.md](CHANGELOG.md)
- 漏洞请通过 [SECURITY.md](SECURITY.md) 中的渠道私下报告
- CI 在 Windows 上验证锁定依赖还原、Release 构建、核心单元测试和双可执行文件便携式发布
- 核心调度包含 DST、极昼极夜和无效设置测试；壁纸、托盘、启动和定位行为仍需手动验证

## 许可证

Dusk 使用 [MIT License](LICENSE)。第三方依赖保留各自的许可证，详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

Copyright © 2026 simplenty
