using System.Diagnostics;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using LargeScreenClockRevived.Models;

namespace LargeScreenClockRevived.Services;

public sealed class CameraActivityService : IDisposable
{

    private const uint MfVersion = 0x00020070;

    private const uint MfStartupLite = 1;

    private static readonly IReadOnlyList<CameraActivity> Empty = Array.Empty<CameraActivity>();

    private IMFSensorActivitiesReportCallback? _callback;
    private IMFSensorActivityMonitor? _monitor;
    private bool _mfStarted;
    private bool _started;

    private volatile IReadOnlyList<CameraActivity> _occupancy = Empty;
    private static readonly ConcurrentDictionary<uint, (string Name, DateTime At)> ProcessCache = new();

    public IReadOnlyList<CameraActivity> Occupancy => _occupancy;

    public bool IsSupported { get; private set; }

    public string? LastError { get; private set; }

    public void StartMonitoring()
    {

        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063))
        {
            IsSupported = false;
            LastError = "摄像头占用检测需要 Windows 10 1703 及以上";
            return;
        }

        if (_started) return;
        try
        {
            EnsureMediaFoundation();

            if (_monitor == null)
            {
                _callback = new ReportCallback(OnActivitiesReport);
                var hr = MfCreateSensorActivityMonitor(_callback, out var monitor);
                if (hr < 0)
                {
                    LastError = $"创建摄像头监视器失败（0x{(uint)hr:X8}）";
                    _callback = null;
                    return;
                }

                _monitor = monitor;
            }

            _monitor.Start();
            _started = true;
            IsSupported = true;
            LastError = null;
            System.Diagnostics.Debug.WriteLine("[摄像头] 开始监控占用状态");
        }
        catch (Exception ex)
        {
            IsSupported = false;
            LastError = $"此系统不支持摄像头占用检测（{ex.GetType().Name}: {ex.Message}）";
            System.Diagnostics.Debug.WriteLine($"[摄像头] 启动失败：{ex}");
        }
    }

    public void StopMonitoring()
    {
        if (!_started) return;
        try
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063)) _monitor?.Stop();
        }
        catch
        {
            // 停止时监视器底层资源可能已失效（如 MF 已被其他组件卸载），失败不影响下方状态复位。
        }

        _started = false;
        _occupancy = Empty;
        System.Diagnostics.Debug.WriteLine("[摄像头] 停止监控");
    }

    public List<CameraDevice> EnumerateDevices()
    {
        var devices = new List<CameraDevice>();
        try
        {
            EnsureMediaFoundation();

            var hr = MfCreateAttributes(out var attributes, 1);
            if (hr < 0) return devices;

            try
            {
                var sourceTypeKey = MfSourceType;
                var sourceType = MfSourceTypeVideoCapture;
                attributes.SetGUID(ref sourceTypeKey, ref sourceType);

                var enumerateHr = MfEnumDeviceSources(attributes, out var array, out var count);
                if (enumerateHr < 0) return devices;

                try
                {
                    for (var i = 0; i < count; i++)
                    {
                        var ptr = Marshal.ReadIntPtr(array, i * IntPtr.Size);
                        if (ptr == IntPtr.Zero) continue;

                        var activate = (IMFAttributes)Marshal.GetObjectForIUnknown(ptr);
                        try
                        {
                            var name = AttrString(activate, MfFriendlyName).Trim();
                            var link = AttrString(activate, MfSymbolicLink).Trim();
                            if (name.Length > 0) devices.Add(new CameraDevice(name, link));
                        }
                        finally
                        {
                            ReleaseCom(activate);
                        }
                    }
                }
                finally
                {
                    for (var i = 0; i < count; i++)
                    {
                        var ptr = Marshal.ReadIntPtr(array, i * IntPtr.Size);
                        if (ptr != IntPtr.Zero) Marshal.Release(ptr);
                    }
                    CoTaskMemFreeRaw(array);
                }
            }
            finally
            {
                ReleaseCom(attributes);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[摄像头] 枚举设备失败：{ex}");
        }

        return devices;
    }

    private void OnActivitiesReport(IMFSensorActivitiesReport report)
    {

        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063)) return;

        var list = new List<CameraActivity>();
        try
        {
            report.GetCount(out var deviceCount);
            for (uint i = 0; i < deviceCount; i++)
            {
                report.GetActivityReport(i, out var device);
                if (device == null) continue;

                try
                {
                    var name = ReadString(device, false).Trim();
                    var link = ReadString(device, true).Trim();
                    if (name.Length == 0 && link.Length == 0) continue;

                    string? process = null;
                    device.GetProcessCount(out var processCount);
                    for (uint j = 0; j < processCount; j++)
                    {
                        device.GetProcessActivity(j, out var activity);
                        if (activity == null) continue;

                        try
                        {
                            activity.GetProcessId(out var pid);
                            var processName = ProcessName(pid);
                            activity.GetStreamingState(out var streaming);
                            if (streaming != 0)
                            {
                                process = processName;
                                break;
                            }
                            process ??= processName;
                        }
                        finally
                        {
                            ReleaseCom(activity);
                        }
                    }

                    if (process != null) list.Add(new CameraActivity(name, link, process));
                }
                finally
                {
                    ReleaseCom(device);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[摄像头] 处理活动上报失败：{ex.Message}");
        }

        _occupancy = list;
    }

    private void EnsureMediaFoundation()
    {
        if (_mfStarted) return;

        var hr = MfStartup(MfVersion, MfStartupLite);
        if (hr < 0) throw new InvalidOperationException($"MFStartup 失败（0x{(uint)hr:X8}）");

        _mfStarted = true;
    }

    private static string ProcessName(uint pid)
    {
        var now = DateTime.UtcNow;
        if (ProcessCache.TryGetValue(pid, out var cached) && (now - cached.At).TotalSeconds < 30)
            return cached.Name;

        try
        {
            using var process = Process.GetProcessById((int)pid);
            var name = process.ProcessName;
            if (ProcessCache.Count > 256) ProcessCache.Clear();
            ProcessCache[pid] = (name, now);
            return name;
        }
        catch { return "未知程序"; }
    }

    private static void ReleaseCom(object? com)
    {
        try { if (com is not null && Marshal.IsComObject(com)) Marshal.ReleaseComObject(com); }
        catch { /* 对象可能已被释放或 RCW 已断开，Release 失败时引用由运行时最终回收 */ }
    }

    private static string AttrString(IMFAttributes attributes, Guid key)
    {
        try
        {
            attributes.GetAllocatedString(ref key, out var value, out _);
            if (value == IntPtr.Zero) return "";
            var text = Marshal.PtrToStringUni(value) ?? "";
            CoTaskMemFreeRaw(value);
            return text;
        }
        catch { return ""; }
    }

    private static unsafe string ReadString(IMFSensorActivityReport device, bool symbolicLink)
    {
        const int Size = 256;
        var buffer = stackalloc char[Size];
        uint written;
        if (symbolicLink) device.GetSymbolicLink(buffer, Size, out written);
        else device.GetFriendlyName(buffer, Size, out written);

        var length = Math.Min((int)written, Size);
        if (length <= 0) return "";
        for (var i = 0; i < length; i++)
        {
            if (buffer[i] != '\0') continue;
            length = i;
            break;
        }
        return new string(buffer, 0, length);
    }

    [DllImport("mf.dll", ExactSpelling = true, EntryPoint = "MFEnumDeviceSources")]
    private static extern int MfEnumDeviceSources(
        IMFAttributes attributes, out IntPtr sourceActivate, out uint count);

    [DllImport("ole32.dll", ExactSpelling = true, EntryPoint = "CoTaskMemFree")]
    private static extern void CoTaskMemFreeRaw(IntPtr memory);

    [DllImport("MFPlat.dll", ExactSpelling = true, EntryPoint = "MFStartup")]
    private static extern int MfStartup(uint version, uint flags);

    [DllImport("MFPlat.dll", ExactSpelling = true, EntryPoint = "MFShutdown")]
    private static extern int MfShutdown();

    [DllImport("MFPlat.dll", ExactSpelling = true, EntryPoint = "MFCreateAttributes")]
    private static extern int MfCreateAttributes(out IMFAttributes attributes, uint initialSize);

    [DllImport("MFSENSORGROUP.dll", ExactSpelling = true, EntryPoint = "MFCreateSensorActivityMonitor")]
    private static extern int MfCreateSensorActivityMonitor(
        IMFSensorActivitiesReportCallback callback, out IMFSensorActivityMonitor monitor);

    private static readonly Guid MfFriendlyName =
        new("60D0E559-52F8-4FA2-BBCE-ACDB34A8EC01");
    private static readonly Guid MfSourceType =
        new("C60AC5FE-252A-478F-A0EF-BC8FA5F7CAD3");
    private static readonly Guid MfSourceTypeVideoCapture =
        new("8AC3587A-4AE7-42D8-99E0-0A6013EEF90F");
    private static readonly Guid MfSymbolicLink =
        new("58F0AAD8-22BF-4F8A-BB3D-D2C4978C6E2F");

    public void Dispose()
    {
        StopMonitoring();

        ReleaseCom(_monitor);
        _monitor = null;
        _callback = null;

        if (!_mfStarted) return;
        try { MfShutdown(); } catch { /* 其他组件可能仍在使用 MF 或已先行 Shutdown，失败不影响本插件状态复位 */ }
        _mfStarted = false;
    }

    [ComImport]
    [Guid("2CD2D921-C447-44A7-A13C-4ADABFC247E3")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFAttributes
    {
        void Slot0();
        void Slot1();
        void Slot2();
        void Slot3();
        void Slot4();
        void Slot5();
        void Slot6();
        void Slot7();
        void Slot8();
        void Slot9();
        void GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
        void Slot11();
        void Slot12();
        void Slot13();
        void Slot14();
        void Slot15();
        void Slot16();
        void Slot17();
        void Slot18();
        void Slot19();
        void Slot20();
        void SetGUID(ref Guid guidKey, ref Guid guidValue);
    }

    [ComImport]
    [Guid("D0CEF145-B3F4-4340-A2E5-7A5080CA05CB")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSensorActivityMonitor
    {
        void Start();
        void Stop();
    }

    [ComImport]
    [Guid("DE5072EE-DBE3-46DC-8A87-B6F631194751")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSensorActivitiesReportCallback
    {
        void OnActivitiesReport(IMFSensorActivitiesReport report);
    }

    [ComImport]
    [Guid("683F7A5E-4A19-43CD-B1A9-DBF4AB3F7777")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSensorActivitiesReport
    {
        void GetCount(out uint count);
        void GetActivityReport(uint index, out IMFSensorActivityReport report);
    }

    [ComImport]
    [Guid("3E8C4BE1-A8C2-4528-90DE-2851BDE5FEAD")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private unsafe interface IMFSensorActivityReport
    {
        void GetFriendlyName(char* buffer, uint cch, out uint written);
        void GetSymbolicLink(char* buffer, uint cch, out uint written);
        void GetProcessCount(out uint count);
        void GetProcessActivity(uint index, out IMFSensorProcessActivity activity);
    }

    [ComImport]
    [Guid("39DC7F4A-B141-4719-813C-A7F46162A2B8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSensorProcessActivity
    {
        void GetProcessId(out uint pid);
        void GetStreamingState(out int streaming);
    }

    private sealed class ReportCallback : IMFSensorActivitiesReportCallback
    {
        private readonly Action<IMFSensorActivitiesReport> _onReport;

        public ReportCallback(Action<IMFSensorActivitiesReport> onReport) => _onReport = onReport;

        public void OnActivitiesReport(IMFSensorActivitiesReport report)
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063)) return;
            try { _onReport(report); }
            catch { /* 回调运行在 MF 线程，异常穿过 COM 边界可能使宿主进程崩溃，吞掉后占用列表保留上次结果 */ }
        }
    }
}
