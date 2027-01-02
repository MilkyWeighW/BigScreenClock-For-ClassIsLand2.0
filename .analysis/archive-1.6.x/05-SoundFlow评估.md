# 录音方案评估（v1.6.0.0 现状）

> 历史背景：1.4.10 时期曾评估用 SoundFlow 替换 NAudio，结论是「不换」。
> **1.6.0.0 现状：NAudio 已完全移除**，教室分贝采集改由 `Services/WaveInCapture.cs` 直接 P/Invoke WinMM
> （`waveIn*`）实现，`DecibelMeterService` 只依赖该轻量封装，不再打包任何第三方音频程序集。

## 当前实现要点

- 采集入口：`DecibelMeterService` 创建/释放 `WaveInCapture`，枚举默认录音设备与设备名。
- 数据格式：16-bit PCM、单声道，采样数据在回调线程计算 RMS/平滑/分级事件，结果通过既有事件通知 UI 线程。
- 设备切换：设置页「音量与记录」可刷新设备列表并保存 `microphoneDeviceId` / `microphoneDeviceName`；
  启动失败时回退默认设备并记录日志。
- 包体：无额外原生库或托管音频 DLL；WinMM 为 Windows 系统库。

## 为什么不再换 SoundFlow

- SoundFlow 底层依赖 miniaudio 原生库，需要按 RID 分发原生二进制并处理插件加载器的依赖路径；
- 现有 WinMM 封装已满足单路麦克风 RMS 采集需求，迁移收益低、回归风险高；
- 只有在未来明确需要跨平台运行时才值得重新评估。
