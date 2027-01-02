# 仓库指南

本指南面向 `LargeScreenClockRevived` 的贡献者。这是一个 ClassIsland 2.1 插件，使用 Avalonia 11.3 渲染全屏教室时钟，目标框架为 `net8.0-windows`。

## 项目结构与模块划分

- `Plugin.cs`：插件入口、设置加载与保存、服务注册。
- `Models/`：`PluginSettings`、`ComponentLayout`、贴纸/文本实例、预设、布局/主题/背景、提醒与课程数据。
- `Services/`：设置与 TOML 存储/事务、预设与 zip 归档、背景协调/合成、会话控制、课表/天气/CI 适配器、WinMM 录音、摄像头占用、地震、一言、文件对话框与托盘等。
- `ViewModels/`：`FullScreenClockViewModel` 按职责拆分为多个 partial 文件（`Clock`、`Course`、`WeekCourses`、`Noise`、`Reminders`、`ReminderLayout`、`CustomText`、`Lifecycle`），另有 `ClockViewModelFactory`。
- `Views/`：`FullScreenClockWindow`、`ClockSurface`、`BackgroundLayer`、`ComponentHost` 及仅调试用的覆盖层。
- `Settings/`：设置页与子面板（`SettingsPage.axaml(.cs)` + `SettingsPageViewModel.*.cs` 分片、`ClockPreviewViewModel`、`ComponentStylePanel`、`StickerPanel`、`TextPanel`、`BackgroundExtrasPanel`）。
- `NoiseDetection/`：RMS 平滑、等级判定、吵闹事件与计数规则。
- `Helpers/`：配色、字体、农历、文本模板（自定义文本变量）、模糊等纯辅助逻辑。
- `tests/LargeScreenClockRevived.Tests/`：xUnit 测试工程（模型、服务、设置页 VM、背景管线、视图模型隔离等）。
- `.analysis/`：根层仅保留当前有效文档（`00-总览`、`02-组件与设置参考`、`03-验证清单`、`04-遗留与风险`），历史文档归档在 `archive-1.6.x/`（含 `archive-1.3.1.1`）。`docs/`：开发与用户文档（`BUILDING.md`、`USER_README.md`）与 `release-notes/`（每版本一份用户向发布说明）。`bin/`、`obj/`、`cipx/`、`devbuild.txt` 为生成产物，已忽略。

## 构建、测试与开发命令

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File ./build.ps1                  # Release DLL + CIPX 包
powershell -NoProfile -ExecutionPolicy Bypass -File ./build.ps1 -Configuration Debug -NoPackage
powershell -NoProfile -ExecutionPolicy Bypass -File ./build.ps1 -Dev -NoRestore  # 五位开发版号
```

环境要求：.NET SDK 8.0+、PowerShell 5.1+；`7z` 可选，仅用于提高 CIPX 压缩率。产物输出到 `bin/<Configuration>/net8.0-windows/` 与 `cipx/`，参数详情见 `docs/BUILDING.md`。

## 编码风格与命名约定

- 沿用现有 C# 风格：4 空格缩进、文件作用域命名空间（如 `namespace LargeScreenClockRevived.Views;`），启用 nullable 与隐式 using。
- 保持 partial 拆分约定：每个职责一个 `类名.职责.cs` 文件。
- 公共类型与成员用 PascalCase；私有字段用 `_camelCase`；异步方法以 `Async` 结尾。
- 代码规范由根目录 `.editorconfig` 固化（4 空格缩进、文件作用域命名空间 IDE0161、私有字段 `_camelCase`），并通过 `Directory.Build.props` 的 `EnforceCodeStyleInBuild` 与 `TreatWarningsAsErrors` 在构建时强制执行；新代码违反规范会直接构建失败。
- 源码与文档统一使用 UTF-8。注释只写不明显的约束，界面文案放在 `.axaml` 中。
- 调试专用文件（`Views/DebugComponentOutlineLayer.cs`、`Views/FullScreenClockWindow.Debug.cs`、`Settings/SettingsPage.Debug.cs`）在 Release 中不参与编译，调用处需做条件保护。

## 测试指南

改动后按以下步骤验证：

1. `pwsh ./build.ps1 -Configuration Debug -Test -NoPackage`：Debug 构建与测试（当前 187 项）。
2. `pwsh ./build.ps1 -Configuration Release -Test`：Release 构建、测试并生成 `cipx/LargeScreenClockRevived.cipx`；确认 CIPX 含 `Tomlyn.dll`。
3. 在 ClassIsland 中加载插件，检查大屏开关、设置页预览、组件布局、预设导入导出、分贝采集与“当前画面”背景。
4. 运行 `git diff --check`，确认无空白错误与误入的生成产物。
5. 更完整的真机检查项见 `.analysis/03-验证清单.md`。

## 沙箱与受限环境注意事项

- 构建与测试统一走 `build.ps1`：SDK 目录缺少 .NET 8 运行时（只有更高版本）时，脚本会设置 `DOTNET_ROLL_FORWARD=Major` 让测试宿主向前滚动运行。绕过脚本手动 `dotnet test` 时需自行设置该变量并显式 `DOTNET_ROOT`，否则报“缺少框架”。
- 在装有火绒等按进程路径信任拦截的安全软件的机器上，`dotnet test` 的 testhost（项目 bin 下每次重新编译、无签名）写 `%TEMP%` 会被拦截，批量抛出 `UnauthorizedAccessException`（如 `lscr-settings-*` 前缀的临时目录），与代码无关；仅工作区可写的受限沙箱也会出现同样现象。`build.ps1` 已自动生成 RunSettings 把 `TEMP`/`TMP` 指向产物区的 `bin/.testtmp` 绕过；手动 `dotnet test` 时需用 RunSettings 的 `RunConfiguration/EnvironmentVariables` 做同样指定，或将 `testhost.exe` 路径加入安全软件信任区：

  ```xml
  <?xml version="1.0" encoding="utf-8"?>
  <RunSettings>
    <RunConfiguration>
      <EnvironmentVariables>
        <TEMP>bin/.testtmp</TEMP>
        <TMP>bin/.testtmp</TMP>
      </EnvironmentVariables>
    </RunConfiguration>
  </RunSettings>
  ```

  判别方法：普通进程在同一位置创建目录成功而 testhost 失败，即为宿主限制而非权限或代码问题。
- `dotnet build` 报 MSB3883 命名管道拒绝（Roslyn 编译服务器）通常是宿主进程限制，可加 `-p:UseSharedCompilation=false` 关闭共享编译绕过。

## 提交与 Pull Request 规范

- 提交标题为简短中文描述，通常带类型前缀：`修复`、`功能`、`性能`、`调试`、`版本`，或 `docs:`/`chore:`；发布提交写作 `发布 vX.Y.Z.0：...`。
- 每次提交聚焦一项逻辑改动，不要提交构建产物。
- 用户可见的改动需更新 `CHANGELOG.md`（面向开发者，记录全量变更细节，含迁移与破坏性变更）；发布时同步提升 `manifest.yml` 的 `version`，并创建 `docs/release-notes/<版本>.md`（面向最终用户，语言通俗易懂、只讲对使用方式的影响，随 CIPX 打包为 `RELEASE_NOTES.md`）。
- PR 需说明改动内容、受影响组件、关联 issue；涉及时钟或设置界面的视觉改动请附截图或短视频。
