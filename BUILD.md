# 构建 BasaltLauncher

仓库包含 C# WinForms 启动器、Python 服务入口、监控脚本和界面资源。构建目标是 Windows x64 自包含单文件。原生推理引擎和运行库使用固定版本的预编译组件，编译启动器无需安装 CUDA 工具链，也无需模型文件或显卡。

## 准备

- Windows x64，安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 和 Python 3.11 或更高版本。本文验证环境使用 .NET SDK 10.0.405、运行时 10.0.16 和 Python 3.13。首次还原 .NET 包需要 NuGet 源或相应本地缓存。
- 下载 [v0.12.0-launcher.1 的 BasaltLauncher.exe](https://github.com/8gkgcom/BasaltLauncher/releases/download/v0.12.0-launcher.1/BasaltLauncher.exe)，放在源码根目录。使用与当前 `runtime-lock.json` 对应的版本。
- 预留数 GiB 空间。从源码根目录打开 PowerShell，依次执行下列命令。任何一步报错时先解决错误，再继续下一步。

```powershell
python .\prepare.py .\BasaltLauncher.exe
dotnet publish .\BasaltLauncher.csproj -c Release -r win-x64 --self-contained true -o .\dist
Get-FileHash .\dist\BasaltLauncher.exe -Algorithm SHA256
```

生成的程序位于 `dist\BasaltLauncher.exe`。运行时只需要这个文件和另行准备的模型。监控页面复用目标系统上的 WebView2。

## 依赖与验证

`prepare.py` 只用 Python 标准库，读取 EXE 时不会执行它。脚本先对照 `runtime-lock.json` 校验整个文件的 SHA-256，然后按清单读取各段并逐项检查长度和摘要。脚本只提取运行库、资源包、WebView2 SDK 程序集和许可文件到 `.runtime`。启动器程序集由本仓库源码编译。更换源 EXE 会使清单失效，校验失败时请核对版本和下载完整性。

| 内容 | 来源 |
| --- | --- |
| 引擎、CUDA、Python 和网页资源 | 版本锁定的六个压缩包 |
| WebView2 SDK 1.0.2903.40、liblzma 与许可文件 | 同一版本的 EXE |
| .NET 运行时、自包含宿主 | .NET SDK 及还原的运行时包 |
| 用户界面、服务入口和监控脚本 | 本仓库的 `*.cs`、`server_host.py`、`basalt-monitor.js` 等 |

初版发布前已在独立目录还原依赖并重新编译，两次生成的 EXE 摘要一致。SDK 版本、依赖和源码变动都可能影响生成文件。本流程覆盖启动器的构建，原生引擎的上游项目和随包补丁见[第三方声明](THIRD_PARTY_NOTICES.md)。

## 目录和设置

`.runtime` 是构建缓存。`bin`、`obj` 和 `dist` 是生成目录。请勿提交这些目录、模型、日志、API 密钥或 `launcher-settings.json`。修改客户端默认值时请同时检查 `ModelHost.cs`、`AdaControls.cs` 和 `BasaltProfiles.cs`。已有用户方案优先使用保存的值。
