using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace LargeScreenClockRevived.Views;

public partial class AboutPopupWindow : Window
{
    private const string RepoUrl = "https://github.com/MilkyWeighW/LargeScreenClockRevived";

    private const string VideoUrl =
        "https://www.bilibili.com/video/BV1b7tH6EEmj/?spm_id_from=333.1387.homepage.video_card.click&vd_source=672e65ac988bbb49080779dccc57cdb2";

    private static readonly string PluginVersion = ReadManifestVersion();

    private readonly DispatcherTimer _autoCloseTimer;
    private readonly DateTime _shownAt = DateTime.Now;

    private static string ReadManifestVersion()
    {
        try
        {
            var dir = Path.GetDirectoryName(typeof(AboutPopupWindow).Assembly.Location);
            if (!string.IsNullOrEmpty(dir))
            {
                var manifestPath = Path.Combine(dir, "manifest.yml");
                if (File.Exists(manifestPath))
                {
                    foreach (var line in File.ReadAllLines(manifestPath))
                    {
                        var trimmed = line.TrimStart();
                        if (trimmed.StartsWith("version:", StringComparison.OrdinalIgnoreCase))
                        {
                            var v = trimmed["version:".Length..].Trim().Trim('"', '\'');
                            if (v.Length > 0) return v;
                        }
                    }
                }
            }
        }
        catch { /* 程序集位置不可用或 manifest.yml 读取失败，此时回退到兜底文案"未知"显示版本号 */ }
        return "未知";
    }

    public AboutPopupWindow() : this(false)
    {
    }

    public AboutPopupWindow(bool light)
    {
        InitializeComponent();

        ApplyTheme(light);

        VersionNumberText.Text = $"版本号：{PluginVersion}";
        var (type, color) = VersionKind(PluginVersion);
        VersionTypeText.Text = type;
        VersionTypeText.Foreground = new SolidColorBrush(Color.Parse(color));

        RepoLinkText.PointerPressed += (_, _) => OpenUrl(RepoUrl);
        VideoLinkText.PointerPressed += (_, _) => OpenUrl(VideoUrl);

        _autoCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _autoCloseTimer.Tick += (_, _) => Close();
        _autoCloseTimer.Start();

        Deactivated += (_, _) =>
                {
                    if ((DateTime.Now - _shownAt).TotalMilliseconds > 500) Close();
                };
        Closed += (_, _) => _autoCloseTimer.Stop();
    }

    private void ApplyTheme(bool light)
    {

        PanelBorder.Background = new SolidColorBrush(light
            ? Color.FromRgb(0xFF, 0xFF, 0xFF)
            : Color.FromRgb(0x14, 0x14, 0x1F));

        PanelBorder.BorderBrush = new SolidColorBrush(light
                    ? Color.FromArgb(0x24, 0x00, 0x00, 0x00)
                    : Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));

        var title = light ? Color.FromRgb(0x14, 0x14, 0x14) : Colors.White;
        var body = light ? Color.FromArgb(0xCC, 0x14, 0x14, 0x14) : Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF);
        var faint = light ? Color.FromArgb(0x66, 0x00, 0x00, 0x00) : Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF);
        var link = light ? Color.FromRgb(0x00, 0x66, 0xCC) : Color.FromRgb(0x6C, 0xB6, 0xFF);
        var divider = light ? Color.FromArgb(0x40, 0x00, 0x00, 0x00) : Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF);

        TitleIcon.Foreground = new SolidColorBrush(title);
        TitleText.Foreground = new SolidColorBrush(title);
        VersionNumberText.Foreground = new SolidColorBrush(title);
        AuthorText.Foreground = new SolidColorBrush(body);
        HintText.Foreground = new SolidColorBrush(faint);
        RepoLinkText.Foreground = new SolidColorBrush(link);
        VideoLinkText.Foreground = new SolidColorBrush(link);
        DividerLine.Fill = new SolidColorBrush(divider);
    }

    private static (string Text, string Color) VersionKind(string version)
    {
        var parts = version.Split('.');

        if (parts.Length >= 5) return ("开发版", "#ff9800");

        var last = parts.Length >= 4 && int.TryParse(parts[^1], out var n) ? n : 0;
        return last != 0 ? ("测试版", "#ff5555") : ("正式版", "#4caf50");
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { /* 系统无默认浏览器或被安全软件拦截时无法打开链接，弹窗保持现状即可 */ }
    }
}
