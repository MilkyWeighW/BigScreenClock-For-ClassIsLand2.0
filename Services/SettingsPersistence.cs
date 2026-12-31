using System.Diagnostics;
using LargeScreenClockRevived.Models;
using Microsoft.Extensions.Hosting;

namespace LargeScreenClockRevived.Services;

public sealed record SettingsSaveResult(long Version, bool Success, Exception? Error)
{
    public static SettingsSaveResult Ok(long version) => new(version, true, null);

    public static SettingsSaveResult Failed(long version, Exception error) => new(version, false, error);
}

public sealed class SettingsPersistence : IHostedService, IDisposable
{
    private enum WriteOutcome
    {
        Success,
        Failed,
        StopRequested,
    }

    private sealed record PendingSnapshot(long Version, byte[] Bytes);

    private sealed class FlushWaiter
    {
        public FlushWaiter(long targetVersion)
        {
            TargetVersion = targetVersion;
            Completion = new TaskCompletionSource<SettingsSaveResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public long TargetVersion { get; }

        public TaskCompletionSource<SettingsSaveResult> Completion { get; }
    }

    private readonly string _path;
    private readonly PluginSettings _settings;
    private readonly Func<string, ReadOnlyMemory<byte>, CancellationToken, Task> _writeAsync;
    private readonly Action<string, ReadOnlyMemory<byte>> _writeSync;
    private readonly TimeSpan _debounceDelay;
    private readonly TimeSpan _retryDelay;
    private readonly int _maxRetries;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly List<FlushWaiter> _waiters = new();

    private PendingSnapshot? _pending;
    private Task? _workerTask;
    private long _version;
    private long _writtenVersion;
    private long _attemptedVersion;
    private bool _flushRequested;
    private bool _started;
    private bool _stopping;
    private bool _disposed;
    private SettingsSaveResult? _lastResult;

    public SettingsPersistence(
        string path,
        PluginSettings settings,
        Func<string, ReadOnlyMemory<byte>, CancellationToken, Task>? writeAsync = null,
        Action<string, ReadOnlyMemory<byte>>? writeSync = null,
        TimeSpan? debounceDelay = null,
        TimeSpan? retryDelay = null,
        int maxRetries = 2)
    {
        _path = path;
        _settings = settings;
        _writeAsync = writeAsync ?? SettingsStore.WriteAtomicAsync;
        _writeSync = writeSync ?? SettingsStore.WriteAtomic;
        _debounceDelay = debounceDelay ?? TimeSpan.FromSeconds(1);
        _retryDelay = retryDelay ?? TimeSpan.FromMilliseconds(200);
        _maxRetries = Math.Max(0, maxRetries);
    }

    public event EventHandler<SettingsSaveResult>? SaveFailed;

    public long CurrentVersion
    {
        get
        {
            lock (_gate) return _version;
        }
    }

    public long WrittenVersion
    {
        get
        {
            lock (_gate) return _writtenVersion;
        }
    }

    public SettingsSaveResult? LastResult
    {
        get
        {
            lock (_gate) return _lastResult;
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_gate)
        {
            if (_started || _stopping) return Task.CompletedTask;
            _started = true;
            _workerTask = Task.Run(WorkerLoopAsync);
        }

        _signal.Release();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        BeginStop();

        Task? worker;
        lock (_gate) worker = _workerTask;

        if (worker is not null)
            await worker.ConfigureAwait(false);
        else
            FlushWithoutWorker();
    }

    public long RequestSave()
    {
        var snapshot = SettingsStore.Serialize(_settings);
        long version;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_stopping)
            {
                Debug.WriteLine("[SettingsPersistence] 服务停止后忽略设置保存请求");
                return _version;
            }

            version = ++_version;
            _pending = new PendingSnapshot(version, snapshot);
            _flushRequested = false;
        }

        _signal.Release();
        return version;
    }

    public Task<SettingsSaveResult> FlushAsync(CancellationToken cancellationToken = default)
    {
        FlushWaiter waiter;
        Task<SettingsSaveResult>? stopWaitTask = null;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_stopping)
            {
                var worker = _workerTask;
                stopWaitTask = worker is null || worker.IsCompleted
                    ? Task.FromResult(ResultForVersionLocked(_version))
                    : WaitForWorkerAfterStopAsync(worker);
                waiter = null!;
            }
            else
            {
                var target = _version;
                if (_pending is null && _writtenVersion >= target)
                    return Task.FromResult(SettingsSaveResult.Ok(target));

                waiter = new FlushWaiter(target);
                _waiters.Add(waiter);
                _flushRequested = true;
            }
        }

        if (stopWaitTask is not null) return stopWaitTask;

        _signal.Release();
        if (!cancellationToken.CanBeCanceled)
            return waiter.Completion.Task;

        return AwaitWaiterAsync(waiter, cancellationToken);
    }

    public void FlushForExit()
    {
        BeginStop();

        Task? worker;
        lock (_gate) worker = _workerTask;

        try
        {
            if (worker is not null)
                worker.GetAwaiter().GetResult();
            else
                FlushWithoutWorker();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SettingsPersistence] 退出前刷盘失败：{ex.Message}");
            PublishFatalError(ex);
        }
    }

    private async Task<SettingsSaveResult> WaitForWorkerAfterStopAsync(Task worker)
    {
        await worker.ConfigureAwait(false);
        lock (_gate) return ResultForVersionLocked(_version);
    }

    private static async Task<SettingsSaveResult> AwaitWaiterAsync(
        FlushWaiter waiter,
        CancellationToken cancellationToken)
    {
        using var registration = cancellationToken.Register(
            static state =>
            {
                var (target, token) = ((FlushWaiter Waiter, CancellationToken Token))state!;
                target.Completion.TrySetCanceled(token);
            },
            (waiter, cancellationToken));
        return await waiter.Completion.Task.ConfigureAwait(false);
    }

    private async Task WorkerLoopAsync()
    {
        try
        {
            while (true)
            {
                PendingSnapshot? work;
                bool stopping;
                lock (_gate)
                {
                    stopping = _stopping;
                    if (stopping)
                    {
                        if (_pending is null)
                        {
                            CompleteAllWaitersLockedForStop();
                            return;
                        }

                        work = _pending;
                        _flushRequested = false;
                    }
                    else if (_pending is not null && (_flushRequested || _pending.Version > _attemptedVersion))
                    {
                        work = _pending;
                    }
                    else
                    {
                        work = null;
                    }
                }

                if (work is null)
                {
                    try
                    {
                        await _signal.WaitAsync(_shutdownCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        continue;
                    }

                    continue;
                }

                if (!stopping && !IsFlushRequested())
                {
                    var shouldWrite = await DebounceAsync(work.Version).ConfigureAwait(false);
                    if (!shouldWrite) continue;
                }

                lock (_gate)
                {
                    if (_stopping) stopping = true;
                    work = _pending;
                    if (work is null) continue;
                }

                var (outcome, error) = await WriteSnapshotAsync(work, stopping).ConfigureAwait(false);
                if (outcome == WriteOutcome.StopRequested)
                    continue;

                var result = outcome == WriteOutcome.Success
                    ? SettingsSaveResult.Ok(work.Version)
                    : SettingsSaveResult.Failed(work.Version, error ?? new IOException("设置保存失败"));

                var stopAfterWrite = false;
                lock (_gate)
                {
                    _attemptedVersion = work.Version;
                    _lastResult = result;
                    if (result.Success)
                    {
                        if (work.Version > _writtenVersion)
                            _writtenVersion = work.Version;
                        if (_pending?.Version == work.Version)
                            _pending = null;
                    }

                    CompleteWaitersLocked(work.Version, result);
                    if (_waiters.Count == 0)
                        _flushRequested = false;

                    if (_stopping)
                    {
                        if (result.Success && _pending is not null)
                        {
                            stopAfterWrite = false;
                        }
                        else
                        {
                            CompleteAllWaitersLockedForStop();
                            stopAfterWrite = true;
                        }
                    }
                }

                if (!result.Success)
                    PublishSaveFailed(result);

                if (stopAfterWrite) return;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SettingsPersistence] 后台保存循环异常退出：{ex}");
            PublishFatalError(ex);
        }
    }

    private async Task<bool> DebounceAsync(long version)
    {
        var remaining = _debounceDelay;
        while (true)
        {
            lock (_gate)
            {
                if (_stopping) return false;
                if (_flushRequested) return true;
                if (_pending is null || _pending.Version != version) return false;
            }

            if (remaining <= TimeSpan.Zero) return true;

            var elapsed = Stopwatch.StartNew();
            try
            {
                await _signal.WaitAsync(remaining, _shutdownCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            finally
            {
                elapsed.Stop();
            }

            lock (_gate)
            {
                if (_stopping) return false;
                if (_flushRequested) return true;
                if (_pending is null) return false;
                if (_pending.Version != version)
                {
                    version = _pending.Version;
                    remaining = _debounceDelay;
                }
                else
                {
                    remaining -= elapsed.Elapsed;
                    if (remaining <= TimeSpan.Zero) return true;
                }
            }
        }
    }

    private async Task<(WriteOutcome Outcome, Exception? Error)> WriteSnapshotAsync(
        PendingSnapshot snapshot,
        bool stopping)
    {
        var attempts = stopping ? 1 : _maxRetries + 1;
        Exception? lastError = null;

        for (var attempt = 0; attempt < attempts; attempt++)
        {
            try
            {
                await _writeAsync(_path, snapshot.Bytes, CancellationToken.None).ConfigureAwait(false);
                return (WriteOutcome.Success, null);
            }
            catch (Exception ex)
            {
                lastError = ex;
                Debug.WriteLine(
                    $"[SettingsPersistence] 保存设置失败（版本 {snapshot.Version}，第 {attempt + 1} 次）：{ex.Message}");

                if (attempt >= attempts - 1) return (WriteOutcome.Failed, ex);
                if (IsStopping()) return (WriteOutcome.StopRequested, null);

                try
                {
                    await Task.Delay(_retryDelay, _shutdownCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return (WriteOutcome.StopRequested, null);
                }
            }
        }

        return (WriteOutcome.Failed, lastError ?? new IOException("设置保存失败"));
    }

    private void FlushWithoutWorker()
    {
        PendingSnapshot? pending;
        lock (_gate) pending = _pending;
        if (pending is null)
        {
            lock (_gate) CompleteAllWaitersLockedForStop();
            return;
        }

        SettingsSaveResult result;
        try
        {
            _writeSync(_path, pending.Bytes);
            result = SettingsSaveResult.Ok(pending.Version);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SettingsPersistence] 退出前同步保存设置失败：{ex.Message}");
            result = SettingsSaveResult.Failed(pending.Version, ex);
        }

        lock (_gate)
        {
            _attemptedVersion = pending.Version;
            _lastResult = result;
            if (result.Success && pending.Version > _writtenVersion)
                _writtenVersion = pending.Version;
            if (result.Success && _pending?.Version == pending.Version)
                _pending = null;
            CompleteAllWaitersLockedForStop();
        }

        if (!result.Success) PublishSaveFailed(result);
    }

    private void BeginStop()
    {
        lock (_gate)
        {
            if (_stopping) return;
            _stopping = true;
        }

        _shutdownCts.Cancel();
        _signal.Release();
    }

    private bool IsFlushRequested()
    {
        lock (_gate) return _flushRequested;
    }

    private bool IsStopping()
    {
        lock (_gate) return _stopping;
    }

    private void CompleteWaitersLocked(long completedVersion, SettingsSaveResult result)
    {
        for (var i = _waiters.Count - 1; i >= 0; i--)
        {
            var waiter = _waiters[i];
            if (waiter.TargetVersion > completedVersion) continue;

            var waiterResult = result.Success
                ? SettingsSaveResult.Ok(waiter.TargetVersion)
                : SettingsSaveResult.Failed(
                    waiter.TargetVersion,
                    result.Error ?? new IOException("设置保存失败"));
            waiter.Completion.TrySetResult(waiterResult);
            _waiters.RemoveAt(i);
        }
    }

    private void CompleteAllWaitersLockedForStop()
    {
        foreach (var waiter in _waiters)
        {
            waiter.Completion.TrySetResult(ResultForVersionLocked(waiter.TargetVersion));
        }

        _waiters.Clear();
        _flushRequested = false;
    }

    private SettingsSaveResult ResultForVersionLocked(long version)
    {
        if (_writtenVersion >= version)
            return SettingsSaveResult.Ok(version);

        var error = _lastResult?.Error ?? new IOException("设置尚未保存完成");
        return SettingsSaveResult.Failed(version, error);
    }

    private void PublishSaveFailed(SettingsSaveResult result)
    {
        try
        {
            SaveFailed?.Invoke(this, result);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SettingsPersistence] SaveFailed 事件处理失败：{ex.Message}");
        }
    }

    private void PublishFatalError(Exception error)
    {
        SettingsSaveResult result;
        lock (_gate)
        {
            result = SettingsSaveResult.Failed(Math.Max(_version, _attemptedVersion), error);
            _lastResult = result;
            CompleteAllWaitersLockedForStop();
        }

        PublishSaveFailed(result);
    }

    public void Dispose()
    {
        if (_disposed) return;

        try
        {
            FlushForExit();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SettingsPersistence] 释放前刷盘失败：{ex.Message}");
        }

        _disposed = true;
        _signal.Dispose();
        _shutdownCts.Dispose();
    }
}
