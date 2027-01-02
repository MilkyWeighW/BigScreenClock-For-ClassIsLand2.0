using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Core.Icons;
using LargeScreenClockRevived.Models;
using Microsoft.Extensions.Hosting;

namespace LargeScreenClockRevived.Services;

public class TrayMenuService : IHostedService, IDisposable
{
    private readonly ClockSessionController _controller;
    private readonly ITaskBarIconService _tray;
    private readonly PluginSettings _settings;
    private NativeMenuItem? _menuItem;
    private NativeMenu? _menu;
    private Bitmap? _icon;
    private bool _disposed;

    public TrayMenuService(
        ClockSessionController controller,
        ITaskBarIconService tray,
        PluginSettings settings)
    {
        _controller = controller;
        _tray = tray;
        _settings = settings;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(2000, cancellationToken);
                if (!_disposed) Dispatcher.UIThread.Post(EnsureRegistered);
            }
            catch (OperationCanceledException) { /* 延迟注册因插件停止被取消,无需再注册托盘菜单 */ }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[TrayMenu] 注册托盘菜单失败: {ex}");
            }
        }, cancellationToken);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (Dispatcher.UIThread.CheckAccess()) DetachMenu();
        else await Dispatcher.UIThread.InvokeAsync(DetachMenu);
    }

    public void EnsureRegistered()
    {
        try
        {
            var menu = _tray.MainTaskBarIcon?.Menu;
            if (menu is null) return;

            if (!ReferenceEquals(_menu, menu))
            {
                DetachMenu();
                _menu = menu;
                menu.NeedsUpdate += OnMenuNeedsUpdate;
            }

            if (!_settings.ShowTrayMenuEntry)
            {
                if (_menuItem is not null && menu.Items.Contains(_menuItem))
                    menu.Items.Remove(_menuItem);
                return;
            }

            if (_menuItem is null)
            {
                _menuItem = new NativeMenuItem
                {
                    Header = "进入大屏时钟",
                    Icon = LoadIcon(),
                    Command = new RelayCommand(() => _controller.Show()),
                };
            }
            if (!menu.Items.Contains(_menuItem))
                menu.Items.Add(_menuItem);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TrayMenu] 添加托盘菜单项失败: {ex}");
        }
    }

    private Bitmap? LoadIcon()
    {
        if (_icon is not null) return _icon;
        try
        {
            // 使用 WinUI / Fluent 图标库里的时钟字形，而不是应用图标。
            var isLight = Application.Current?.ActualThemeVariant == ThemeVariant.Light;
            var glyph = new TextBlock
            {
                Text = FluentIcons.ClockRegular,
                FontFamily = ClassIsland.Core.AppBase.FluentIconsFontFamily,
                FontSize = 16,
                Foreground = isLight ? Brushes.Black : Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var host = new Grid
            {
                Width = 16,
                Height = 16,
                Children = { glyph },
            };
            var size = new Size(16, 16);
            host.Measure(size);
            host.Arrange(new Rect(size));

            using var target = new RenderTargetBitmap(new PixelSize(16, 16), new Vector(96, 96));
            target.Render(host);
            using var stream = new MemoryStream();
            target.Save(stream);
            stream.Position = 0;
            _icon = new Bitmap(stream);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TrayMenu] 生成菜单图标失败: {ex}");
        }

        return _icon;
    }

    private void OnMenuNeedsUpdate(object? sender, EventArgs e)
    {
        if (!_disposed) EnsureRegistered();
    }

    private void DetachMenu()
    {
        if (_menu is not null)
        {
            _menu.NeedsUpdate -= OnMenuNeedsUpdate;
            if (_menuItem is not null && _menu.Items.Contains(_menuItem))
                _menu.Items.Remove(_menuItem);
        }

        _menu = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (Dispatcher.UIThread.CheckAccess())
        {
            DetachMenu();
            _icon?.Dispose();
            _icon = null;
            _menuItem = null;
        }
        else Dispatcher.UIThread.Post(() =>
        {
            DetachMenu();
            _icon?.Dispose();
            _icon = null;
            _menuItem = null;
        });
    }
}
