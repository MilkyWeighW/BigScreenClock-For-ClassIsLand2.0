using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Shared.Enums;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace LargeScreenClockRevived.Services;

public class AutoTriggerService : BackgroundService
{
    private readonly PluginSettings _settings;
    private readonly FullScreenClockViewModel _viewModel;
    private readonly IServiceProvider _serviceProvider;
    private ILessonsService? _lessonsService;

    public AutoTriggerService(
        PluginSettings settings,
        FullScreenClockViewModel viewModel,
        IServiceProvider serviceProvider)
    {
        _settings = settings;
        _viewModel = viewModel;
        _serviceProvider = serviceProvider;

        Plugin.ServiceProvider = serviceProvider;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {

        await Task.Delay(1000, stoppingToken);

        try
        {
            _lessonsService = _serviceProvider.GetService<ILessonsService>();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AutoTrigger] 无法获取 ILessonsService: {ex}");
            return;
        }

        if (_lessonsService == null)
        {
            System.Diagnostics.Debug.WriteLine("[AutoTrigger] ILessonsService 不可用，自动触发禁用");
            return;
        }

        _lessonsService.OnClass += OnClassOrStateChanged;
        _lessonsService.OnAfterSchool += OnAfterSchool;
        _lessonsService.CurrentTimeStateChanged += OnClassOrStateChanged;

        DoCheck();

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {

        }
        finally
        {
            _lessonsService.OnClass -= OnClassOrStateChanged;
            _lessonsService.OnAfterSchool -= OnAfterSchool;
            _lessonsService.CurrentTimeStateChanged -= OnClassOrStateChanged;
        }
    }

    private void OnClassOrStateChanged(object? sender, EventArgs e)
    {
        DoCheck();
    }

    private void OnAfterSchool(object? sender, EventArgs e)
    {
        _viewModel.Hide();
    }

    private void DoCheck()
    {
        if (_lessonsService == null) return;

        var currentState = _lessonsService.CurrentState;
        var currentSubject = _lessonsService.CurrentSubject;

        if (currentState == TimeState.OnClass)
        {
            string? subjectName = currentSubject?.Name;

            var subjectId = CiCourseIdentity.TryGetCurrentClassSubjectId(_lessonsService);
            if (_settings.IsTargetCourse(subjectName, subjectId))
            {

                _viewModel.Show();
            }
            else if (_viewModel.IsWindowVisible)
            {

                _viewModel.Hide();
            }
        }
    }
}
