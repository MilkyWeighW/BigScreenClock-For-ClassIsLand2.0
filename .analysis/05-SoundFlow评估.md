# SoundFlow 替代 NAudio 的可行性评估（1.4.10，只评估不替换）

> 结论先说：**现在不换。** 迁移收益与成本严重倒挂，只有「以后要跨平台」这一种情况值得重启评估。
> 本文只回答「能不能、值不值、要动多少」，不含任何代码改动。

## 1. 现状：我们到底用了 NAudio 的什么

| 用到的东西 | 用途 | 代码位置 |
| --- | --- | --- |
| `NAudio.Wave.WaveInEvent` | 默认录音设备、16-bit PCM、单声道、轮询取峰值 | `Services/DecibelMeterService.cs`、`NoiseDetection/*` |
| `NAudio.Wave.WaveFormat` | 只是构造上面那个设备 | 同上 |

也就是说：**我们用的是 NAudio 里最薄的一层 WinMM 录音封装**，不含播放、混音、编码、ASIO、WASAPI。

包体成本（Release 输出实测，2026-11-22）：

- `NAudio.Core.dll` 187,904 B
- `NAudio.WinMM.dll` 57,344 B
- 合计约 **245 KB**，占当时 `cipx`（845,402 B）的约 29%（cipx 是压缩包，压缩后占比更低）。

## 2. 候选：SoundFlow 是什么

- NuGet 包 `SoundFlow`，当前稳定版 **1.4.2**，描述为「a powerful and extensible cross-platform .NET audio engine」，
  覆盖 playback / recording / effects / analysis / visualization（见 [nuget.org/packages/SoundFlow](https://www.nuget.org/packages/SoundFlow)）。
- 底层是 miniaudio，所以「跨平台」是真的：Windows / Linux / macOS 都能录。
- 另有 `SoundFlow.Extensions.WebRtc.Apm`（回声消除/降噪）等扩展，属于我们用不上的能力。

## 3. 迁移成本

| 维度 | 现状 | 换 SoundFlow 要付的代价 |
| --- | --- | --- |
| 设备枚举 | `WaveInEvent` + `WaveInEvent.DeviceCount` | `AudioEngine` + 设备/格式协商，API 完全不同 |
| 数据回调 | `DataAvailable` 事件（16-bit PCM） | 引擎的 `DataAvailable` 委托，缓冲区语义与线程模型都不同 |
| 采样格式 | 固定 16-bit，自己转 `double` 算 RMS/峰值 | 要做格式适配层（float32 为主） |
| 原生依赖 | 无（WinMM 是系统 dll） | **要随插件带 miniaudio 原生库**，按 RID 分发；ClassIsland 的插件加载器对我们的依赖目录没有约定，得像 WebView2 那样自己 `SetDllDirectory`（参考 `Services/WebView2Availability.cs`） |
| 包体 | 245 KB 托管 dll | 托管 dll 之外再加 1 份原生库（几百 KB 量级，按架构可能更多），净增 |
| 稳定性 | 已在大屏上跑过多个学期 | 全新音频线程/设备生命周期，静音设备、独占占用、睡眠唤醒这些坑要重新踩一遍 |

工作量粗估：**2~3 天**（含设备枚举、格式适配、静音/异常路径、真机回归），而收益是「包体可能不降反升 + 多一个原生依赖」。

## 4. 判定

| 问题 | 回答 |
| --- | --- |
| 能用 SoundFlow 吗？ | 能，录音能力完整，API 足够做峰值/分贝统计 |
| 现在该换吗？ | **不该**。插件是 `net8.0-windows`、manifest `supportedOSPlatforms: [Windows]`，跨平台是伪需求 |
| 包体会变小吗？ | 不会。托管部分可能相近，但要多带 miniaudio 原生库 |
| 什么时候重启评估？ | 真要发布 Linux/macOS 版时；或者 NAudio.WinMM 在某个 Windows 版本上出兼容问题、而 SoundFlow 已被验证时 |

## 5. 如果将来要换，最小改造清单

1. 抽一个 `IAudioCaptureSource` 接口（`Start/Stop`、`SampleAvailable(double rms, double peak)`），把 `DecibelMeterService` 里对 `WaveInEvent` 的直接依赖收口；
2. 写 `NaudioCaptureSource`（现有实现原样搬进去）与 `SoundFlowCaptureSource` 两个实现；
3. 用设置项或编译开关切换，先在真机跑一学期再删旧实现；
4. 原生库的加载路径按 `WebView2Availability` 那套做（`SetDllDirectory` + 失败降级）。
