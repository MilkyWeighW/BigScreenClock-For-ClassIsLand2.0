using System.Collections.Concurrent;
using System.Text.Json;
using LargeScreenClockRevived.Models;
using LargeScreenClockRevived.Services;
using Xunit;

namespace LargeScreenClockRevived.Tests.Services;

public sealed class SettingsPersistenceTests
{
    private static PluginSettings NewSettings(string title = "initial")
        => new() { WindowTitle = title };

    private static string ReadJson(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.GetProperty("windowTitle").GetString() ?? "";
    }

    [Fact]
    public async Task RapidModificationsCoalesceIntoOneWrite()
    {
        var directory = Path.Combine(Path.GetTempPath(), "lscr-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "Settings.json");
            var settings = NewSettings();
            var writes = 0;
            var persistence = new SettingsPersistence(
                path,
                settings,
                writeAsync: (target, bytes, _) =>
                {
                    Interlocked.Increment(ref writes);
                    SettingsStore.WriteAtomic(target, bytes);
                    return Task.CompletedTask;
                },
                debounceDelay: TimeSpan.FromMilliseconds(80),
                retryDelay: TimeSpan.FromMilliseconds(10));

            await persistence.StartAsync(CancellationToken.None);
            for (var i = 0; i < 50; i++)
            {
                settings.WindowTitle = "v" + i;
                persistence.RequestSave();
                await Task.Delay(1);
            }

            var result = await persistence.FlushAsync();

            Assert.True(result.Success);
            Assert.True(writes <= 2, $"expected coalesced writes, got {writes}");
            Assert.Equal("v49", ReadJson(path));
            await persistence.StopAsync(CancellationToken.None);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task SlowWriteKeepsOnlyLatestPendingSnapshot()
    {
        var directory = Path.Combine(Path.GetTempPath(), "lscr-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "Settings.json");
            var settings = NewSettings("one");
            var active = 0;
            var maxActive = 0;
            var firstWriteStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseFirstWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var writes = 0;

            var persistence = new SettingsPersistence(
                path,
                settings,
                writeAsync: async (target, bytes, _) =>
                {
                    var nowActive = Interlocked.Increment(ref active);
                    InterlockedMax(ref maxActive, nowActive);
                    var writeNumber = Interlocked.Increment(ref writes);
                    if (writeNumber == 1)
                    {
                        firstWriteStarted.TrySetResult();
                        await releaseFirstWrite.Task;
                    }

                    SettingsStore.WriteAtomic(target, bytes);
                    Interlocked.Decrement(ref active);
                },
                debounceDelay: TimeSpan.FromMilliseconds(1),
                retryDelay: TimeSpan.FromMilliseconds(5));

            await persistence.StartAsync(CancellationToken.None);
            settings.WindowTitle = "first";
            persistence.RequestSave();
            await firstWriteStarted.Task;

            settings.WindowTitle = "second";
            persistence.RequestSave();
            settings.WindowTitle = "third";
            persistence.RequestSave();

            releaseFirstWrite.TrySetResult();
            var result = await persistence.FlushAsync();

            Assert.True(result.Success);
            Assert.Equal(1, maxActive);
            Assert.Equal("third", ReadJson(path));
            await persistence.StopAsync(CancellationToken.None);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task FailedWriteRetriesAndReportsFailure()
    {
        var directory = Path.Combine(Path.GetTempPath(), "lscr-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "Settings.json");
            var settings = NewSettings();
            var attempts = 0;
            var failures = new ConcurrentQueue<SettingsSaveResult>();
            var persistence = new SettingsPersistence(
                path,
                settings,
                writeAsync: (_, _, _) =>
                {
                    Interlocked.Increment(ref attempts);
                    throw new IOException("disk full");
                },
                debounceDelay: TimeSpan.FromMilliseconds(1),
                retryDelay: TimeSpan.FromMilliseconds(1),
                maxRetries: 2);
            persistence.SaveFailed += (_, result) => failures.Enqueue(result);

            await persistence.StartAsync(CancellationToken.None);
            settings.WindowTitle = "never written";
            var version = persistence.RequestSave();
            var result = await persistence.FlushAsync();

            Assert.False(result.Success);
            Assert.NotNull(result.Error);
            Assert.Equal(3, attempts);
            Assert.Equal(version, result.Version);
            Assert.True(failures.TryDequeue(out var reported));
            Assert.False(reported!.Success);
            Assert.False(File.Exists(path));
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
            await persistence.StopAsync(CancellationToken.None);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ConcurrentFlushesShareOneWriteAndComplete()
    {
        var directory = Path.Combine(Path.GetTempPath(), "lscr-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "Settings.json");
            var settings = NewSettings();
            var writes = 0;
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var persistence = new SettingsPersistence(
                path,
                settings,
                writeAsync: async (target, bytes, _) =>
                {
                    Interlocked.Increment(ref writes);
                    await gate.Task;
                    SettingsStore.WriteAtomic(target, bytes);
                },
                debounceDelay: TimeSpan.FromMilliseconds(1),
                retryDelay: TimeSpan.FromMilliseconds(1));

            await persistence.StartAsync(CancellationToken.None);
            settings.WindowTitle = "shared";
            persistence.RequestSave();
            var flushes = Enumerable.Range(0, 16).Select(_ => persistence.FlushAsync()).ToArray();
            await Task.Delay(20);
            gate.TrySetResult();
            var results = await Task.WhenAll(flushes);

            Assert.All(results, result => Assert.True(result.Success));
            Assert.Equal(1, writes);
            Assert.Equal("shared", ReadJson(path));
            await persistence.StopAsync(CancellationToken.None);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ImmediateStopCancelsDebounceAndWritesLatestSnapshot()
    {
        var directory = Path.Combine(Path.GetTempPath(), "lscr-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "Settings.json");
            var settings = NewSettings("old");
            var persistence = new SettingsPersistence(
                path,
                settings,
                debounceDelay: TimeSpan.FromMinutes(1),
                retryDelay: TimeSpan.FromMilliseconds(10));

            await persistence.StartAsync(CancellationToken.None);
            settings.WindowTitle = "latest";
            persistence.RequestSave();
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            await persistence.StopAsync(CancellationToken.None);
            stopwatch.Stop();

            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5));
            Assert.Equal("latest", ReadJson(path));
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task StopCancelsSlowRetryAndWritesLatestSnapshot()
    {
        var directory = Path.Combine(Path.GetTempPath(), "lscr-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "Settings.json");
            var settings = NewSettings("retry");
            var attempts = 0;
            var firstFailure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var persistence = new SettingsPersistence(
                path,
                settings,
                writeAsync: (target, bytes, _) =>
                {
                    var attempt = Interlocked.Increment(ref attempts);
                    if (attempt == 1)
                    {
                        firstFailure.TrySetResult();
                        throw new IOException("transient");
                    }

                    SettingsStore.WriteAtomic(target, bytes);
                    return Task.CompletedTask;
                },
                debounceDelay: TimeSpan.FromMilliseconds(1),
                retryDelay: TimeSpan.FromMinutes(1),
                maxRetries: 3);

            await persistence.StartAsync(CancellationToken.None);
            persistence.RequestSave();
            await firstFailure.Task;

            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            await persistence.StopAsync(CancellationToken.None);
            stopwatch.Stop();

            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5));
            Assert.Equal(2, attempts);
            Assert.True(persistence.LastResult?.Success);
            Assert.Equal("retry", ReadJson(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ExitFlushWritesPendingSnapshotWithoutWorker()
    {
        var directory = Path.Combine(Path.GetTempPath(), "lscr-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "Settings.json");
            var settings = NewSettings("pending");
            var persistence = new SettingsPersistence(
                path,
                settings,
                debounceDelay: TimeSpan.FromMinutes(1),
                retryDelay: TimeSpan.FromMilliseconds(1));

            persistence.RequestSave();
            persistence.FlushForExit();

            Assert.Equal("pending", ReadJson(path));
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
            Assert.True(persistence.LastResult?.Success);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task AtomicWriteReplacesExistingFileAndLeavesNoTempFiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), "lscr-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "Settings.json");
            var first = NewSettings("first");
            var second = NewSettings("second");

            SettingsStore.WriteAtomic(path, SettingsStore.Serialize(first));
            SettingsStore.WriteAtomic(path, SettingsStore.Serialize(second));

            Assert.Equal("second", ReadJson(path));
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RequestSaveCapturesImmutableSnapshot()
    {
        var directory = Path.Combine(Path.GetTempPath(), "lscr-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "Settings.json");
            var settings = NewSettings("before");
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            byte[]? captured = null;
            var persistence = new SettingsPersistence(
                path,
                settings,
                writeAsync: async (_, bytes, _) =>
                {
                    captured = bytes.ToArray();
                    entered.TrySetResult();
                    await release.Task;
                },
                debounceDelay: TimeSpan.FromMilliseconds(1),
                retryDelay: TimeSpan.FromMilliseconds(1));

            await persistence.StartAsync(CancellationToken.None);
            settings.WindowTitle = "before";
            persistence.RequestSave();
            await entered.Task;
            settings.WindowTitle = "after";
            release.TrySetResult();

            var result = await persistence.FlushAsync();

            Assert.True(result.Success);
            Assert.NotNull(captured);
            using var document = JsonDocument.Parse(captured!);
            Assert.Equal("before", document.RootElement.GetProperty("windowTitle").GetString());
            await persistence.StopAsync(CancellationToken.None);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task FailedFlushCanRetryOnNextFlush()
    {
        var directory = Path.Combine(Path.GetTempPath(), "lscr-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "Settings.json");
            var settings = NewSettings("recover");
            var attempts = 0;
            var persistence = new SettingsPersistence(
                path,
                settings,
                writeAsync: (target, bytes, _) =>
                {
                    if (Interlocked.Increment(ref attempts) <= 3)
                        throw new IOException("temporary failure");
                    SettingsStore.WriteAtomic(target, bytes);
                    return Task.CompletedTask;
                },
                debounceDelay: TimeSpan.FromMilliseconds(1),
                retryDelay: TimeSpan.FromMilliseconds(1),
                maxRetries: 2);

            await persistence.StartAsync(CancellationToken.None);
            persistence.RequestSave();
            var failed = await persistence.FlushAsync();
            Assert.False(failed.Success);
            Assert.False(File.Exists(path));

            var recovered = await persistence.FlushAsync();
            Assert.True(recovered.Success);
            Assert.Equal("recover", ReadJson(path));
            await persistence.StopAsync(CancellationToken.None);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void AtomicWriteCleansTempFileWhenReplacementFails()
    {
        var directory = Path.Combine(Path.GetTempPath(), "lscr-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var targetDirectory = Path.Combine(directory, "Settings.json");
            Directory.CreateDirectory(targetDirectory);

            var error = Record.Exception(() => SettingsStore.WriteAtomic(
                targetDirectory,
                SettingsStore.Serialize(NewSettings())));

            Assert.NotNull(error);
            Assert.True(Directory.Exists(targetDirectory));
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void InterlockedMax(ref int location, int value)
    {
        int current;
        while ((current = Volatile.Read(ref location)) < value)
        {
            if (Interlocked.CompareExchange(ref location, value, current) == current) return;
        }
    }
}
