# 大屏时钟 · 开发说明

面向教室大屏的 ClassIsland 插件，使用 Avalonia 11.3 渲染全屏时钟、教室分贝、天气与文本提醒、自定义文本（支持一言变量）、剩余课程、摄像头占用和地震预警。

用户安装与功能说明见 [USER_README.md](docs/USER_README.md)；构建命令与参数见 [BUILDING.md](docs/BUILDING.md)。

## 环境

- Windows 10 1809（17763）或更新版本
- ClassIsland 2.1+，`manifest.yml` 声明 `apiVersion: 2.1.0.0`
- .NET SDK 8.0+（目标框架 `net8.0-windows`）
- PowerShell 5.1+；CIPX 打包额外使用 `7z`（缺失时退回内置压缩）

## 目录

| 路径 | 职责 |
| --- | --- |
| `Plugin.cs` | 插件入口：加载设置、迁移、注册服务、保存与退出清理 |
| `Models/` | 设置模型、组件目录、背景/贴纸存储、课程与提醒数据 |
| `Services/` | 设置读写、壁纸/截屏、WinMM 录音、摄像头占用、一言、课表读取、预设、托盘 |
| `ViewModels/` | 大屏时钟状态、课程与周课表、音量统计、提醒布局与生命周期 |
| `Views/` | 全屏窗口、`ClockSurface`、背景层、组件宿主 |
| `Settings/` | 设置页与组件/贴纸/背景子面板 |
| `NoiseDetection/` | RMS 平滑、等级判定、吵闹事件与计数规则 |
| `Helpers/` | 配色与字体、农历、图像模糊、诊断等纯辅助逻辑 |

## 结构与数据流

1. `Plugin.Initialize` 通过 `SettingsStore` 使用 `Tomlyn` 读取 TOML 配置 `Settings.toml`（解析失败直接回退默认配置），再注册服务。
2. `SettingsPage` 直接绑定 `PluginSettings` 与设置页视图模型；修改后经防抖队列异步落盘，退出时同步刷盘。
3. `FullScreenClockViewModel` 聚合课程、天气、提醒、音量和一言状态，驱动 `ClockSurface` 与 `BackgroundLayer`；一言内容通过 `{hitokoto}` / `{hitokoto_from}` 注入自定义文本。
4. `ComponentHost` 按 `ComponentLayout` 应用缩放、位置、透明度、字体和文字材质；各组件可独立重叠。
5. `BackgroundLayer` 依次处理背景层（纯色/壁纸/自定义图片/当前画面，含亮度、景深、模糊和色调叠加）和组件层；预览使用 20% 尺寸并延迟刷新。
6. 壁纸在启动或手动刷新时重载；「当前画面」在每次打开大屏时重新截取。

## 平台实现

- **音频**：`WaveInCapture` 直接 P/Invoke `winmm.dll`，44.1 kHz / 16 bit / 单声道 PCM，无 NAudio 依赖。
- **摄像头**：`CameraActivityService` 使用精简的 Media Foundation COM 接口声明与 `MFEnumDeviceSources`，检测设备占用；Windows 10 1703+ 支持。
- **截屏**：`ScreenCaptureService` 使用 GDI `BitBlt` / `StretchBlt` / `GetDIBits`。
- **置顶与壁纸路径**：直接 P/Invoke `user32.dll`；不依赖 CsWin32 或 WebView2。
- **打包**：交付包只包含插件 DLL、`manifest.yml`、图标和用户版 `README.md`。

## 设置与迁移

- 运行配置位于 ClassIsland 的插件配置目录，主文件为 `Settings.toml`（TOML 结构化配置）。
- 背景图与贴纸图片复制到配置目录下的资源目录，原图移动不影响插件。
- 新增或改变默认值时，提升 `PluginSettings` 中的对应迁移版本，只在旧值精确匹配时修正，避免覆盖用户自定义。
- 预设内容以 TOML 保存，`TomlFormatter` 会让不同配置段之间留出空行；`PresetStore` 负责预设内容的捕获、恢复与导入导出文档，`PresetArchive` 负责将预设及引用的贴纸/背景图等文件打包为 zip 输出到配置目录下的 `presets` 文件夹并支持解压导入。

## 构建与版本

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File ./build.ps1 -Configuration Debug -NoPackage
```

完整说明见 [BUILDING.md](docs/BUILDING.md)。

- `manifest.yml` 的 `version` 是对外四位版本号。
- 构建默认传入 `DevBuild=0`，生成正式版本；`-Dev` 生成第五位递增开发号，计数保存在 `devbuild.txt`。
- Release 禁用 PDB 与 XML 文档，包内不携带 NuGet 运行库。

## 验证

项目目前没有自动化测试工程，提交前至少执行：

1. `build.ps1 -Configuration Debug -NoPackage`：确认零编译错误。
2. `build.ps1 -Configuration Release`：确认 CIPX 可生成且体积满足发布要求。
3. 在 ClassIsland 中加载插件，检查大屏开关、设置页、预设导入导出、音量采集和当前画面刷新。
4. 检查 `git diff --check`，确认未提交生成产物与临时文件。

## 约定

- 源码使用 UTF-8；注释只保留解释非显而易见的约束或算法，UI 长说明迁移到用户 README。
- 设置页与共享 UI 保持 Avalonia 11.3 / ClassIsland 约定；不改动无关模块。
- 时间与课程逻辑以 ClassIsland 服务为准，JSON 读取仅作为兼容回退。

## 许可

作者：sokumei、MilkyWeighW
仓库：https://github.com/MilkyWeighW/LargeScreenClockRevived
许可证：GNU General Public License v3.0，详见 [LICENSE](LICENSE)。
