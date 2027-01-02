using System.Runtime.InteropServices;

namespace LargeScreenClockRevived.Services;

internal sealed class WaveInCapture : IDisposable
{
    private const uint WaveMapper = uint.MaxValue;
    private const uint CallbackEvent = 0x00050000;
    private const uint HeaderDone = 0x00000001;
    private const uint HeaderPrepared = 0x00000002;
    private const ushort PcmFormat = 1;
    private const uint NoError = 0;
    internal const int SampleRate = 44100;
    private const int BufferCount = 4;

    public static int DeviceCount => (int)WaveInGetNumDevs();

    internal readonly record struct MicrophoneDeviceInfo(int Id, string Name);

    public static IReadOnlyList<MicrophoneDeviceInfo> EnumerateDevices()
    {
        var devices = new List<MicrophoneDeviceInfo>
        {
            new(-1, GetDeviceName(-1)),
        };

        var count = Math.Max(0, DeviceCount);
        for (var i = 0; i < count; i++)
            devices.Add(new(i, GetDeviceName(i)));
        return devices;
    }

    internal static string GetDeviceName(int id)
    {
        try
        {
            var caps = new WaveInCaps();
            var deviceId = id < 0 ? new UIntPtr(uint.MaxValue) : new UIntPtr((uint)id);
            var result = WaveInGetDevCapsW(deviceId, out caps, (uint)Marshal.SizeOf<WaveInCaps>());
            if (result == NoError && !string.IsNullOrWhiteSpace(caps.Name))
                return caps.Name.Trim();
        }
        catch
        {
            // 设备被占用、刚插拔或驱动异常时查询能力会失败，回退到默认名称即可。
        }

        return id < 0 ? "系统默认麦克风" : $"麦克风 {id + 1}";
    }

    private readonly AutoResetEvent _signal = new(false);
    private readonly List<IntPtr> _headers = new(BufferCount);
    private readonly List<IntPtr> _buffers = new(BufferCount);

    private IntPtr _handle;
    private Task? _loop;
    private Action<byte[], int>? _onData;
    private Action<Exception?>? _onStopped;
    private byte[] _buffer = Array.Empty<byte>();
    private int _bufferBytes;
    private int _disposed;
    private int _nativeCleaned;
    private volatile bool _stopping;

    public void Start(uint deviceId, int bufferMs, Action<byte[], int> onData, Action<Exception?>? onStopped)
    {
        if (_handle != IntPtr.Zero) throw new InvalidOperationException("WaveIn already started");

        _onData = onData;
        _onStopped = onStopped;
        _bufferBytes = SampleRate * Math.Clamp(bufferMs, 100, 1000) / 1000 * 2;
        _buffer = new byte[_bufferBytes];

        var format = new WaveFormatEx
        {
            FormatTag = PcmFormat,
            Channels = 1,
            SamplesPerSec = SampleRate,
            AvgBytesPerSec = SampleRate * 2,
            BlockAlign = 2,
            BitsPerSample = 16,
        };

        try
        {
            var result = WaveInOpen(out _handle, deviceId, ref format,
                _signal.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CallbackEvent);
            if (result != NoError)
            {
                _handle = IntPtr.Zero;
                throw new InvalidOperationException($"waveInOpen failed: {result}");
            }

            var headerSize = (uint)Marshal.SizeOf<WaveHdr>();
            for (var i = 0; i < BufferCount; i++)
            {
                var data = Marshal.AllocHGlobal(_bufferBytes);
                var header = Marshal.AllocHGlobal((int)headerSize);
                _buffers.Add(data);
                _headers.Add(header);

                var value = new WaveHdr { Data = data, BufferLength = (uint)_bufferBytes };
                Marshal.StructureToPtr(value, header, false);

                result = WaveInPrepareHeader(_handle, header, headerSize);
                if (result != NoError) throw new InvalidOperationException($"waveInPrepareHeader failed: {result}");

                result = WaveInAddBuffer(_handle, header, headerSize);
                if (result != NoError) throw new InvalidOperationException($"waveInAddBuffer failed: {result}");
            }

            result = WaveInStart(_handle);
            if (result != NoError) throw new InvalidOperationException($"waveInStart failed: {result}");
            _loop = Task.Run(ReadLoop);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void ReadLoop()
    {
        var headerSize = (uint)Marshal.SizeOf<WaveHdr>();
        while (!_stopping)
        {
            try { _signal.WaitOne(); }
            catch (ObjectDisposedException) { return; }
            if (_stopping) return;

            for (var i = 0; i < _headers.Count && !_stopping; i++)
            {
                var header = _headers[i];
                var value = Marshal.PtrToStructure<WaveHdr>(header);
                if ((value.Flags & HeaderDone) == 0) continue;

                if (value.BytesRecorded > 0)
                {
                    var count = (int)Math.Min(value.BytesRecorded, value.BufferLength);
                    Marshal.Copy(value.Data, _buffer, 0, count);
                    try { _onData?.Invoke(_buffer, count); }
                    catch (Exception ex)
                    {
                        _onStopped?.Invoke(ex);
                        return;
                    }
                }

                value.Flags &= HeaderPrepared;
                value.BytesRecorded = 0;
                Marshal.StructureToPtr(value, header, false);
                if (_stopping) return;
                var result = WaveInAddBuffer(_handle, header, headerSize);
                if (result != NoError)
                {
                    _onStopped?.Invoke(new InvalidOperationException($"waveInAddBuffer failed: {result}"));
                    return;
                }
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stopping = true;

        if (_handle != IntPtr.Zero)
        {
            try { WaveInStop(_handle); } catch { /* 停止时设备可能已被拔出或句柄已失效，失败不影响后续 Reset 与清理 */ }
            try { WaveInReset(_handle); } catch { /* 设备可能已不可用，未归还的缓冲随句柄关闭由系统回收，仍需继续清理托管内存 */ }
        }
        try { _signal.Set(); } catch { /* 读取循环或并发路径可能已释放该事件，置位失败即无需再唤醒 */ }
        var loop = _loop;
        if (loop is null)
        {
            CleanupNative();
            return;
        }

        var finished = false;
        try { finished = loop.Wait(1000); } catch { /* 任务可能已结束或被释放，等待抛错时按未完成处理，交给 ContinueWith 兜底清理 */ }
        if (finished || loop.IsCompleted)
        {
            CleanupNative();
            return;
        }

        _ = loop.ContinueWith(_ => CleanupNative(), TaskScheduler.Default);
    }

    private void CleanupNative()
    {
        if (Interlocked.Exchange(ref _nativeCleaned, 1) != 0) return;

        var handle = _handle;
        _handle = IntPtr.Zero;
        var headerSize = (uint)Marshal.SizeOf<WaveHdr>();
        if (handle != IntPtr.Zero)
        {
            foreach (var header in _headers)
                try { WaveInUnprepareHeader(handle, header, headerSize); } catch { /* 清理阶段 Unprepare 失败也要继续释放头与缓冲内存，避免泄漏 */ }
        }

        foreach (var header in _headers) Marshal.FreeHGlobal(header);
        foreach (var buffer in _buffers) Marshal.FreeHGlobal(buffer);
        _headers.Clear();
        _buffers.Clear();

        if (handle != IntPtr.Zero) try { WaveInClose(handle); } catch { /* 设备可能已拔出导致关闭失败，缓冲均已释放，无需补救 */ }
        try { _signal.Dispose(); } catch { /* 事件可能已被并发 Dispose 提前释放，重复释放安全 */ }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveFormatEx
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort ExtraSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHdr
    {
        public IntPtr Data;
        public uint BufferLength;
        public uint BytesRecorded;
        public IntPtr User;
        public uint Flags;
        public uint Loops;
        public IntPtr Next;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WaveInCaps
    {
        public ushort ManufacturerId;
        public ushort ProductId;
        public uint DriverVersion;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Name;

        public uint Formats;
        public ushort Channels;
        public ushort Reserved;
    }

    [DllImport("winmm.dll", EntryPoint = "waveInGetNumDevs")]
    private static extern uint WaveInGetNumDevs();

    [DllImport("winmm.dll", EntryPoint = "waveInGetDevCapsW", CharSet = CharSet.Unicode)]
    private static extern uint WaveInGetDevCapsW(UIntPtr deviceId, out WaveInCaps caps, uint size);

    [DllImport("winmm.dll", EntryPoint = "waveInOpen", SetLastError = true)]
    private static extern uint WaveInOpen(out IntPtr handle, uint deviceId, ref WaveFormatEx format,
        IntPtr callback, IntPtr instance, uint flags);

    [DllImport("winmm.dll", EntryPoint = "waveInClose")]
    private static extern uint WaveInClose(IntPtr handle);

    [DllImport("winmm.dll", EntryPoint = "waveInPrepareHeader")]
    private static extern uint WaveInPrepareHeader(IntPtr handle, IntPtr header, uint size);

    [DllImport("winmm.dll", EntryPoint = "waveInUnprepareHeader")]
    private static extern uint WaveInUnprepareHeader(IntPtr handle, IntPtr header, uint size);

    [DllImport("winmm.dll", EntryPoint = "waveInAddBuffer")]
    private static extern uint WaveInAddBuffer(IntPtr handle, IntPtr header, uint size);

    [DllImport("winmm.dll", EntryPoint = "waveInStart")]
    private static extern uint WaveInStart(IntPtr handle);

    [DllImport("winmm.dll", EntryPoint = "waveInStop")]
    private static extern uint WaveInStop(IntPtr handle);

    [DllImport("winmm.dll", EntryPoint = "waveInReset")]
    private static extern uint WaveInReset(IntPtr handle);
}
