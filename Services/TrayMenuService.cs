using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Services;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace LargeScreenClockRevived.Services;

public class TrayMenuService : IHostedService, IDisposable
{
    private readonly FullScreenClockViewModel _viewModel;
    private readonly IServiceProvider _serviceProvider;
    private readonly PluginSettings _settings;
    private NativeMenuItem? _menuItem;
    private NativeMenu? _menu;
    private bool _disposed;

    public TrayMenuService(
        FullScreenClockViewModel viewModel,
        IServiceProvider serviceProvider,
        PluginSettings settings)
    {
        _viewModel = viewModel;
        _serviceProvider = serviceProvider;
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
            catch (OperationCanceledException) { }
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
            var tray = _serviceProvider.GetService<ITaskBarIconService>();
            if (tray is null) return;
            var menu = tray.MainTaskBarIcon?.Menu;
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
                    Command = new RelayCommand(() => _viewModel.Show()),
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
        if (Dispatcher.UIThread.CheckAccess()) DetachMenu();
        else Dispatcher.UIThread.Post(() =>
        {
            DetachMenu();
            _menuItem = null;
        });
    }
}
