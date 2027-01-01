using System.Windows.Input;

namespace LargeScreenClockRevived.Settings;

public sealed class AsyncCommand : ICommand
{
    private readonly Func<object?, CancellationToken, Task> _execute;
    private readonly Func<object?, bool>? _canExecute;
    private CancellationTokenSource? _cts;
    private bool _isRunning;

    public AsyncCommand(
        Func<object?, CancellationToken, Task> execute,
        Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;

    public event EventHandler<string>? ErrorReported;

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (_isRunning == value) return;
            _isRunning = value;
            RaiseCanExecuteChanged();
        }
    }

    public string? LastError { get; private set; }

    public bool CanExecute(object? parameter)
        => !IsRunning && (_canExecute?.Invoke(parameter) ?? true);

    public async void Execute(object? parameter)
        => await ExecuteAsync(parameter);

    public async Task ExecuteAsync(object? parameter = null)
    {
        if (!CanExecute(parameter)) return;
        using var cts = new CancellationTokenSource();
        _cts = cts;
        IsRunning = true;
        LastError = null;
        try
        {
            await _execute(parameter, cts.Token);
        }
        catch (OperationCanceledException)
        {
            LastError = "操作已取消";
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            ErrorReported?.Invoke(this, ex.Message);
        }
        finally
        {
            _cts = null;
            IsRunning = false;
        }
    }

    public void Cancel() => _cts?.Cancel();

    private void RaiseCanExecuteChanged()
        => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
