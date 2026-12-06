using System.Runtime.InteropServices;

namespace RGfanboy.Discovery;

internal sealed class AmdGpuSensors : IDisposable
{
    private const string Library = "amdadlx64.dll";
    private const int Ok = 0;
    private const int AlreadyInitialized = 2;

    // Zero-based slots in the original ADLX C interface vtables.
    private const int InterfaceRelease = 1;
    private const int SystemGetGpus = 1;
    private const int SystemGetPerformanceMonitoring = 9;
    private const int ListBegin = 5;
    private const int ListEnd = 6;
    private const int TypedListAt = 11;
    private const int GpuName = 7;
    private const int MonitoringStartTracking = 11;
    private const int MonitoringStopTracking = 12;
    private const int MonitoringGetGpuMetricsHistory = 14;
    private const int MonitoringGetCurrentGpuMetrics = 18;
    private const int MonitoringGetSupportedGpuMetrics = 21;
    private const int SupportsUsage = 3;
    private const int SupportsEdgeTemperature = 6;
    private const int SupportsHotspotTemperature = 7;
    private const int SupportsFanSpeed = 10;
    private const int MetricsUsage = 4;
    private const int MetricsEdgeTemperature = 7;
    private const int MetricsHotspotTemperature = 8;
    private const int MetricsFanSpeed = 11;

    private readonly nint system;
    private readonly object gate = new();
    private int trackingUsers;
    private bool tracking => trackingUsers > 0;
    private nint monitoring;

    private AmdGpuSensors(nint system, nint monitoring, bool tracking)
    {
        this.system = system;
        this.monitoring = monitoring;
        trackingUsers = tracking ? 1 : 0;
    }

    internal static AmdGpuSensors Open(bool trackHistory)
    {
        Check(ADLXQueryFullVersion(out ulong version), "querying the driver API version");
        int result = ADLXInitialize(version, out nint system);
        if (result == AlreadyInitialized)
            throw new InvalidOperationException("ADLX was already initialised in this process.");

        Check(result, "initialising the driver API");
        nint monitoring = 0;
        try
        {
            Check(Method<GetPointer>(system, SystemGetPerformanceMonitoring)(system, out monitoring),
                "opening performance monitoring");
            if (monitoring == 0)
                throw new InvalidOperationException("The AMD driver returned an empty performance monitoring interface.");

            if (trackHistory)
            {
                Check(Method<TrackingCommand>(monitoring, MonitoringStartTracking)(monitoring),
                    "starting GPU metrics tracking");
            }

            return new AmdGpuSensors(system, monitoring, trackHistory);
        }
        catch
        {
            Release(monitoring);
            ADLXTerminate();
            throw;
        }
    }

    internal IReadOnlyList<GpuReading> Read()
    {
        lock (gate)
            return ReadCore();
    }

    private IReadOnlyList<GpuReading> ReadCore()
    {
        ObjectDisposedException.ThrowIf(monitoring == 0, this);
        Check(Method<GetPointer>(system, SystemGetGpus)(system, out nint gpus), "enumerating GPUs");
        try
        {
            return ReadGpus(gpus);
        }
        finally
        {
            Release(gpus);
        }
    }

    internal IDisposable Track()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(monitoring == 0, this);
            if (!tracking)
                Check(Method<TrackingCommand>(monitoring, MonitoringStartTracking)(monitoring), "starting GPU metrics tracking");
            trackingUsers++;
        }
        return new TrackingSession(this);
    }

    private void StopTracking()
    {
        lock (gate)
        {
            if (monitoring == 0)
                return;
            if (trackingUsers == 1)
                Check(Method<TrackingCommand>(monitoring, MonitoringStopTracking)(monitoring), "stopping GPU metrics tracking");
            trackingUsers--;
        }
    }

    private sealed class TrackingSession(AmdGpuSensors owner) : IDisposable
    {
        private AmdGpuSensors? sensor = owner;
        public void Dispose() => Interlocked.Exchange(ref sensor, null)?.StopTracking();
    }

    public void Dispose()
    {
        lock (gate)
            DisposeCore();
    }

    private void DisposeCore()
    {
        nint activeMonitoring = monitoring;
        if (activeMonitoring == 0)
            return;

        monitoring = 0;
        try
        {
            if (tracking)
            {
                Check(Method<TrackingCommand>(activeMonitoring, MonitoringStopTracking)(activeMonitoring),
                    "stopping GPU metrics tracking");
            }
        }
        finally
        {
            Release(activeMonitoring);
            Check(ADLXTerminate(), "releasing the driver API");
        }
    }

    private List<GpuReading> ReadGpus(nint gpus)
    {
        var readings = new List<GpuReading>();
        uint begin = Method<GetIndex>(gpus, ListBegin)(gpus);
        uint end = Method<GetIndex>(gpus, ListEnd)(gpus);
        var at = Method<GetItem>(gpus, TypedListAt);
        for (uint index = begin; index < end; index++)
        {
            Check(at(gpus, index, out nint gpu), $"reading GPU index {index}");
            try
            {
                string name = Method<GetPointer>(gpu, GpuName)(gpu, out nint namePointer) == Ok
                    ? Marshal.PtrToStringAnsi(namePointer) ?? $"AMD GPU {index}"
                    : $"AMD GPU {index}";

                readings.Add(ReadGpu(gpu, name));
            }
            finally
            {
                Release(gpu);
            }
        }

        return readings;
    }

    private GpuReading ReadGpu(nint gpu, string name)
    {
        var getSupport = Method<GetMetrics>(monitoring, MonitoringGetSupportedGpuMetrics);
        if (getSupport(monitoring, gpu, out nint support) != Ok)
            return new GpuReading(name, null, null, null);

        try
        {
            return ReadSupportedMetrics(gpu, name, support);
        }
        finally
        {
            Release(support);
        }
    }

    private GpuReading ReadSupportedMetrics(nint gpu, string name, nint support)
    {
        nint metrics = tracking ? ReadLatestTrackedMetrics(gpu) : 0;
        if (metrics == 0)
            metrics = ReadCurrentMetrics(gpu);
        if (metrics == 0)
            return new GpuReading(name, null, null, null);

        try
        {
            double? edge = IsSupported(support, SupportsEdgeTemperature)
                ? ReadDouble(metrics, MetricsEdgeTemperature)
                : null;
            double? hotspot = IsSupported(support, SupportsHotspotTemperature)
                ? ReadDouble(metrics, MetricsHotspotTemperature)
                : null;
            int? rpm = IsSupported(support, SupportsFanSpeed) &&
                       Method<GetInt32>(metrics, MetricsFanSpeed)(metrics, out int speed) == Ok && speed >= 0
                ? speed
                : null;
            double? usage = IsSupported(support, SupportsUsage) ? ReadDouble(metrics, MetricsUsage) : null;
            return new GpuReading(name, edge, hotspot, rpm, usage is >= 0 and <= 100 ? usage : null);
        }
        finally
        {
            Release(metrics);
        }
    }

    private nint ReadCurrentMetrics(nint gpu)
    {
        var getMetrics = Method<GetMetrics>(monitoring, MonitoringGetCurrentGpuMetrics);
        return getMetrics(monitoring, gpu, out nint metrics) == Ok ? metrics : 0;
    }

    private nint ReadLatestTrackedMetrics(nint gpu)
    {
        var getHistory = Method<GetHistory>(monitoring, MonitoringGetGpuMetricsHistory);
        // A zero time range asks ADLX for its latest tracked sample.
        if (getHistory(monitoring, gpu, 0, 0, out nint history) != Ok || history == 0)
            return 0;

        try
        {
            uint begin = Method<GetIndex>(history, ListBegin)(history);
            uint end = Method<GetIndex>(history, ListEnd)(history);
            if (end <= begin)
                return 0;

            var at = Method<GetItem>(history, TypedListAt);
            return at(history, end - 1, out nint metrics) == Ok ? metrics : 0;
        }
        finally
        {
            Release(history);
        }
    }

    private static bool IsSupported(nint support, int slot) =>
        Method<GetFlag>(support, slot)(support, out byte supported) == Ok && supported != 0;

    private static double? ReadDouble(nint metrics, int slot) =>
        Method<GetDouble>(metrics, slot)(metrics, out double value) == Ok && double.IsFinite(value)
            ? value : null;

    private static T Method<T>(nint instance, int slot) where T : Delegate
    {
        if (instance == 0)
            throw new InvalidOperationException("The AMD driver returned an empty ADLX interface.");

        nint table = Marshal.ReadIntPtr(instance);
        return Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(table, slot * IntPtr.Size));
    }

    private static void Release(nint instance)
    {
        if (instance != 0)
            Method<ReleaseInterface>(instance, InterfaceRelease)(instance);
    }

    private static void Check(int result, string operation)
    {
        if (result != Ok)
            throw new InvalidOperationException($"AMD ADLX error {result} while {operation}.");
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetPointer(nint self, out nint value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint GetIndex(nint self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetItem(nint self, uint index, out nint value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetMetrics(nint self, nint gpu, out nint value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetHistory(nint self, nint gpu, int startMs, int stopMs, out nint list);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int TrackingCommand(nint self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDouble(nint self, out double value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetInt32(nint self, out int value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetFlag(nint self, out byte value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ReleaseInterface(nint self);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int ADLXQueryFullVersion(out ulong version);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int ADLXInitialize(ulong version, out nint system);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int ADLXTerminate();
}
