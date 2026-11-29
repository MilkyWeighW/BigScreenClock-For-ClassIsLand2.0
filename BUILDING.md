# 构建与打包

面向要自己编译这个插件的人。功能说明与使用方式见 [README.md](README.md)。

## 环境要求

* Windows 10 1809（17763）或更新版本
* .NET SDK 8.0+
* PowerShell 7（脚本用了 `pwsh`）

## 一键构建

```powershell
pwsh -File ./build.ps1
```

参数：

| 参数 | 作用 |
| --- | --- |
| （无） | 打对外发布版，四位版本号 |
| `-Dev` | 五位开发版号（`1.4.10.3.1` 这种），本机自用 |
| `-NoRestore` | 跳过 `dotnet restore` |
| `-Clean` | 先清理再构建 |
| `-Help` | 列出全部参数 |

构建用命名互斥量 `Global\bsclock-build` 串行，同一台机器同时只跑一份。
发布链路是「本机构建 → 手动上传 cipx」，仓库不含 CI。

## 产物

| 路径 | 说明 |
| --- | --- |
| `bin/<Configuration>/net8.0-windows/LargeScreenClockRevived.dll` | 插件程序集 |
| `bin/<Configuration>/net8.0-windows/manifest.yml` | 已盖号的运行时清单 |
| `cipx/LargeScreenClockRevived.cipx` | 可直接安装 / 发布的插件包 |

## 包体

Release 包约 **600 KB**。打包前会剔掉运行时不用的文件（见 csproj 的 `TrimCipxPayload`）：

| 文件 | 未压缩大小 | 说明 |
| --- | --- | --- |
| `Microsoft.Web.WebView2.Core.xml` | 615 KB | NuGet 的 XML 文档，运行时不读 |
| `runtimes/win-arm64/native/WebView2Loader.dll` | 180 KB | 原生 ARM64 宿主才用；需要时 `-p:KeepArm64WebView2Loader=true` |
| `LargeScreenClockRevived.pdb` | 383 KB | 仅 Release 剔 |
| `runtimes/win-x86/native/WebView2Loader.dll` | 155 KB | 32 位宿主才用；需要时 `-p:KeepX86WebView2Loader=true` |

`NativeMethods.txt` 里只列实际调用的 Windows API：CsWin32 生成的是编译期代码，
清单越短，主程序集越小（本轮已清掉未使用的 5 项，主程序集 684 → 654 KB）。

## 版本号

* `manifest.yml` 里的 `version` 是**对外版本**，只有四位（如 `1.4.10.3`）。
* 开发版由 `LargeScreenClockRevived.csproj` 里的 `StampDevBuild` 任务在本机盖号：
  每次 `build` 在打包产物（`bin` 里那份 `manifest.yml` 与 `cipx`）上追加一位递增序号，
  源码与上传夹里看不到它。`devbuild.txt` 记着上一次的号，换四位号会自动从 `.1` 重新数。
* 五位号 ClassIsland 能加载、日志照原样显示；但它的更新检查走 `Version.TryParse`，
  五位号解析失败会被跳过 —— 内部开发版天然流不出去。
* `apiVersion` 跟随编译所用 SDK（当前 PluginSdk 2.1.0.1 → `2.1.0.0`），升级 SDK 时同步修改。
* 要出对外那份：`dotnet build -c Release -t:Rebuild -p:DevBuild=0`。

## 在受限环境里构建

Avalonia 的构建服务会往 `%LOCALAPPDATA%\AvaloniaUI\BuildServices\buildtasks.log` 写遥测日志。
在沙箱、只读配置文件、或者别的受限环境里，这一步会以 `MSB4018 / UnauthorizedAccessException` 失败，
而 XAML 编译其实已经通过了。这时把遥测任务的触发条件清空即可：

```powershell
dotnet build LargeScreenClockRevived.csproj -c Debug -p:UsedAvaloniaProducts=
```

普通桌面环境不需要这个参数，直接 `build.ps1` 就行。
