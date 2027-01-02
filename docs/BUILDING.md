# 构建

## 环境

- Windows 10 1809+
- .NET SDK 8.0+
- PowerShell 5.1+
- 7-Zip（可选，用于生成最小 CIPX；缺失时回退到内置 ZIP）

## 命令

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File ./build.ps1
```

默认生成 Release 正式版和 CIPX。脚本会查找可用 SDK、还原依赖、构建并打包。

| 参数 | 作用 |
| --- | --- |
| `-Configuration Debug` | 构建 Debug；默认 `Release` |
| `-Dev` | 使用五位递增开发版本号 |
| `-NoRestore` | 跳过还原 |
| `-Clean` | 先清理当前配置 |
| `-NoPackage` | 只编译 DLL，不生成 CIPX |
| `-Help` | 显示帮助 |

## 打包

构建始终关闭 SDK 自带的 `CreateCipx`，由 `build.ps1` 组装精简包：

1. 写入盖戳后的 `manifest.yml`。
2. 只收集插件 DLL、清单、`icon.png`、`docs/USER_README.md`（包内改名为 `README.md`）和当前版本的发布说明 `docs/release-notes/<版本>.md`（包内改名为 `RELEASE_NOTES.md`，缺失时仅警告）。
3. 优先用 `7z` 最大压缩生成 CIPX；没有时用 `System.IO.Compression.ZipFile`。
4. 计算 CIPX 的 MD5 并写入 `cipx/checksums.md`。

Release 会关闭 PDB，包内不带 deps.json、XML 文档或第三方运行库。

## 产物

| 路径 | 说明 |
| --- | --- |
| `bin/<Configuration>/net8.0-windows/LargeScreenClockRevived.dll` | 插件程序集 |
| `bin/<Configuration>/net8.0-windows/manifest.yml` | 运行时清单 |
| `cipx/LargeScreenClockRevived.cipx` | 插件包 |
| `cipx/checksums.md` | 包校验信息 |
| `docs/release-notes/<版本>.md` | 用户向发布说明，随包分发为 `RELEASE_NOTES.md` |

## 版本

- `manifest.yml` 的 `version` 是四位对外版本号。
- 默认传入 `DevBuild=0`，保持正式版本。
- `-Dev` 在输出清单上追加第五位递增序号，计数保存在 `devbuild.txt`，不要提交该文件。
- `devbuild.txt` 需为两行：基准版本号、正整数计数；版本不匹配或格式非法时自动从 1 重新计数并输出警告，计数递增有溢出保护。

## 持续集成

`.github/workflows/ci.yml` 在 `windows-latest` 上执行：还原 → `build.ps1 -Configuration Debug -Test -NoPackage`（含 187 项测试）→ `build.ps1 -Dev -NoRestore`（五位开发版构建与打包）→ 上传 `cipx/*.cipx` 产物。CI 上测试同样必须经 `build.ps1`，原因见下节。

## 手动运行测试注意（RunSettings）

`build.ps1` 跑测试时会自动生成 RunSettings，把测试宿主的 `TEMP`/`TMP` 指向产物区 `bin/.testtmp`。**在干净环境下裸跑 `dotnet test` 不会带上这份 RunSettings**，测试宿主写 `%TEMP%` 时可能被安全软件（如火绒）按进程路径拦截，表现为大量与 `lscr-settings-*` 临时目录相关的 `UnauthorizedAccessException` 假失败——这与代码无关。

本地干净环境手动测试时，任选其一：

1. 直接用 `build.ps1 -Test`（推荐，自动处理）。
2. 裸跑 `dotnet test` 时显式传 `--settings <RunSettings 文件>`，其中 `RunConfiguration/EnvironmentVariables` 把 `TEMP`/`TMP` 指向本地可写目录。
3. 将 `tests/LargeScreenClockRevived.Tests/bin/Debug/net8.0-windows/` 加入安全软件信任区。

## 排错

若 `dotnet --info` 正常但构建报 SDK 无法解析，通常是 SDK 安装不完整。可重新安装：

```powershell
scoop install versions/dotnet-sdk-lts
scoop reset dotnet-sdk-lts
```
