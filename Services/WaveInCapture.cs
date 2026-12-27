using System.Runtime.InteropServices;

namespace LargeScreenClockRevived.Services;

internal sealed class WaveInCapture : IDisposable
{
    private const uint WaveMapper = uint.MaxValue;
    private const uint CallbackEvent = 0x00050000;
    private const uint HeaderDone = 0x00000001;
    private const ushort PcmFormat = 1;
    private const uint NoError = 0;
    internal const int SampleRate = 44100;
    private const int BufferCount = 4;

    public static int DeviceCount => (int)WaveInGetNumDevs();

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

                value.Flags = 0;
                value.BytesRecorded = 0;
                Marshal.StructureToPtr(value, header, false);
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
            try { WaveInStop(_handle); } catch { }
            try { WaveInReset(_handle); } catch { }
        }
        try { _signal.Set(); } catch { }
        try { _loop?.Wait(1000); } catch { }

        var headerSize = (uint)Marshal.SizeOf<WaveHdr>();
        if (_handle != IntPtr.Zero)
        {
            foreach (var header in _headers)
                try { WaveInUnprepareHeader(_handle, header, headerSize); } catch { }
        }

        foreach (var header in _headers) Marshal.FreeHGlobal(header);
        foreach (var buffer in _buffers) Marshal.FreeHGlobal(buffer);
        _headers.Clear();
        _buffers.Clear();

        if (_handle != IntPtr.Zero) try { WaveInClose(_handle); } catch { }
        _handle = IntPtr.Zero;
        _signal.Dispose();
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

    [DllImport("winmm.dll", EntryPoint = "waveInGetNumDevs")]
    private static extern uint WaveInGetNumDevs();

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
