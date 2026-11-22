using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Services;

/// <summary>「背景高斯模糊」实时档实际用上的后端（设置页小字提示用）。</summary>
public enum BackgroundBlurBackend
{
    /// <summary>不是实时模糊（纯色/壁纸/静态/网页），或大屏还没打开。</summary>
    None,

    /// <summary>Avalonia 的丙烯材质（<see cref="ExperimentalAcrylicBorder"/> + AcrylicBlur 透明级别，GPU 合成）。</summary>
    Acrylic,

    /// <summary>回退到 Windows 的 <see cref="NativeBlur"/>（DWM SetWindowCompositionAttribute）。</summary>
    Dwm,

    /// <summary>静态模糊：用获取时截下的固定模糊位图铺底。</summary>
    Static,
}

/// <summary>
/// 实时模糊的「丙烯优先、DWM 兜底」判定与状态（1.4.10 第 12 条）。
///
/// 为什么丙烯放前面：<see cref="ExperimentalAcrylicBorder"/> 走 Avalonia 合成器（Windows 上是
/// AcrylicBlur 透明级别，GPU 合成），不依赖未公开 API；不可用/合成失败时才回退到
/// <see cref="NativeBlur"/> 的 DWM blur-behind。判定只用两个稳定信号：
/// 1. 窗口最终拿到的 <see cref="TopLevel.ActualTransparencyLevel"/> 是不是 AcrylicBlur；
/// 2. 打开/关闭 DWM 的 API 返回值。
/// 两者都失败就报告 <see cref="BackgroundBlurBackend.None"/>，窗口退回纯色底。
///
/// 本类不接管窗口：窗口透明提示、DWM 开关仍在 <c>FullScreenClockWindow.Background</c> 里，
/// 这里只负责「建材质 + 记录当前后端 + 给设置页一句人话」。
/// </summary>
public static class AcrylicBackdropService
{
    private static readonly object Gate = new();
    private static BackgroundBlurBackend _current = BackgroundBlurBackend.None;

    /// <summary>当前大屏实际使用的实时模糊后端；大屏没打开时是 None。</summary>
    public static BackgroundBlurBackend Current
    {
        get { lock (Gate) return _current; }
    }

    /// <summary>后端变化（设置页据此刷新提示文字）。</summary>
    public static event EventHandler? BackendChanged;

    /// <summary>窗口渲染出 AcrylicBlur 透明级别 = 丙烯材质真的合成了。</summary>
    public static bool IsAcrylicComposited(TopLevel? topLevel)
        => topLevel is not null && topLevel.ActualTransparencyLevel == WindowTransparencyLevel.AcrylicBlur;

    /// <summary>
    /// 建一份丙烯材质。颜色跟随背景色，只取一点色调；最终观感仍由窗口背后的真实画面决定。
    /// 建不出来（极端精简的渲染后端）返回 null，调用方随后回退 DWM。
    /// </summary>
    public static ExperimentalAcrylicMaterial? CreateMaterial(string? backgroundHex)
    {
        try
        {
            return new ExperimentalAcrylicMaterial
            {
                // Digger：让合成器去「挖」窗口背后（桌面）的画面来糊；None 只会画纯色，没有模糊效果。
                BackgroundSource = AcrylicBackgroundSource.Digger,
                TintColor = ParseColor(backgroundHex),
                TintOpacity = 0.35,
                MaterialOpacity = 0.85,
                FallbackColor = Colors.Transparent,
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>记录当前后端（只在真的变了的时候通知，避免拖滑块时刷屏）。</summary>
    public static void Report(BackgroundBlurBackend backend)
    {
        lock (Gate)
        {
            if (_current == backend) return;
            _current = backend;
        }

        try { BackendChanged?.Invoke(null, EventArgs.Empty); } catch { }
    }

    /// <summary>设置页那一行小字：按当前设置与已知后端说明「现在用的是哪一种」。</summary>
    public static string Describe(PluginSettings? settings)
    {
        if (settings is null) return "实时模糊：大屏打开后自动选择";

        var kind = (BackgroundKind)settings.BackgroundKind;
        if (kind != BackgroundKind.NativeBlur) return "实时模糊：当前背景类型不使用它";

        if (settings.BackgroundBlurMode == 1)
            return "静态模糊：用获取时截下的固定模糊图铺底，桌面变了要点「重新获取壁纸」";

        return Current switch
        {
            BackgroundBlurBackend.Acrylic => "当前：Avalonia 丙烯材质（GPU 合成）",
            BackgroundBlurBackend.Dwm => "当前：Windows DWM 实时模糊（丙烯不可用时的回退方案）",
            BackgroundBlurBackend.Static => "当前：静态模糊",
            _ => "当前：大屏打开后自动判定；丙烯与 DWM 都不可用时退回纯色底",
        };
    }

    private static Color ParseColor(string? hex)
    {
        try
        {
            return string.IsNullOrWhiteSpace(hex) ? Colors.Black : Color.Parse(hex);
        }
        catch
        {
            return Colors.Black;
        }
    }
}
