using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RGfanboy_Desktop;

internal static class OutputServiceHost
{
    internal const uint Stopped = 1;
    private const uint StartPending = 2;
    internal const uint StopPending = 3;
    internal const uint Running = 4;
    private const uint OwnProcess = 0x10;
    private const uint AcceptStop = 0x1;
    private const uint AcceptPreshutdown = 0x100;
    private const uint ControlStop = 1;
    private const uint ControlPreshutdown = 15;
    private const uint ErrorServiceDoesNotExist = 1060;
    private const uint ErrorExceptionInService = 1064;

    internal static int Run()
    {
        var table = new ServiceTableEntry[] { new(WindowsOutputService.Name, ServiceMain), default };
        return StartServiceCtrlDispatcher(table) ? 0 : Marshal.GetLastWin32Error();
    }

    private static void ServiceMain(uint count, nint arguments)
    {
        using var stop = new CancellationTokenSource();
        var gate = new object();
        uint checkpoint = 0;
        nint handle = 0;
        ControlCallback handler = Control;
        handle = RegisterServiceCtrlHandlerEx(WindowsOutputService.Name, handler, 0);
        if (handle == 0)
            return;

        try
        {
            lock (gate)
            {
                Report(StartPending);
                if (!stop.IsCancellationRequested)
                    Report(Running);
            }

            var worker = Task.Run(() => ServiceOutputs.Run(stop.Token));
            while (!worker.IsCompleted)
            {
                Task.WhenAny(worker, Task.Delay(TimeSpan.FromSeconds(1))).GetAwaiter().GetResult();
                lock (gate)
                {
                    if (stop.IsCancellationRequested && !worker.IsCompleted)
                        Report(StopPending);
                }
            }
            worker.GetAwaiter().GetResult();
            lock (gate)
                Report(Stopped);
        }
        catch (Exception error)
        {
            WindowsOutputService.LogError("Service", error);
            lock (gate)
                Report(Stopped, ErrorExceptionInService);
        }
        finally
        {
            GC.KeepAlive(handler);
        }

        uint Control(uint request, uint eventType, nint eventData, nint context)
        {
            if (request is ControlStop or ControlPreshutdown)
            {
                lock (gate)
                {
                    if (!stop.IsCancellationRequested)
                    {
                        Report(StopPending);
                        stop.Cancel();
                    }
                }
            }
            return 0;
        }

        void Report(uint state, uint error = 0)
        {
            bool pending = state is StartPending or StopPending;
            var status = new ServiceStatus
            {
                ServiceType = OwnProcess,
                State = state,
                ControlsAccepted = state == Running ? AcceptStop | AcceptPreshutdown : 0,
                Win32ExitCode = error,
                Checkpoint = pending ? ++checkpoint : 0,
                WaitHint = pending ? 5000u : 0
            };
            SetServiceStatus(handle, in status);
        }
    }

    internal static uint? Query()
    {
        using var manager = OpenSCManager(null, null, 1);
        if (manager.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        using var service = OpenService(manager, WindowsOutputService.Name, 4);
        if (service.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            if (error == ErrorServiceDoesNotExist)
                return null;
            throw new Win32Exception(error);
        }
        if (!QueryServiceStatus(service, out var status))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return status.State;
    }

    internal static void SetPreshutdownTimeout()
    {
        using var manager = OpenSCManager(null, null, 1);
        if (manager.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        using var service = OpenService(manager, WindowsOutputService.Name, 2);
        if (service.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        uint timeout = 75_000; // Existing BIOS restoration checks may take up to 60 seconds.
        if (!ChangeServiceConfig2(service, 7, in timeout))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void ServiceMainCallback(uint count, nint arguments);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint ControlCallback(uint request, uint eventType, nint eventData, nint context);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private readonly struct ServiceTableEntry(string? name, ServiceMainCallback? callback)
    {
        [MarshalAs(UnmanagedType.LPWStr)] private readonly string? serviceName = name;
        [MarshalAs(UnmanagedType.FunctionPtr)] private readonly ServiceMainCallback? serviceMain = callback;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        internal uint ServiceType;
        internal uint State;
        internal uint ControlsAccepted;
        internal uint Win32ExitCode;
        internal uint ServiceSpecificExitCode;
        internal uint Checkpoint;
        internal uint WaitHint;
    }

    private sealed class ServiceHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
    {
        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StartServiceCtrlDispatcher([In] ServiceTableEntry[] table);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint RegisterServiceCtrlHandlerEx(string name, ControlCallback callback, nint context);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetServiceStatus(nint handle, in ServiceStatus status);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ServiceHandle OpenSCManager(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ServiceHandle OpenService(ServiceHandle manager, string name, uint access);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatus(ServiceHandle service, out ServiceStatus status);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfig2(ServiceHandle service, uint level, in uint settings);

    [DllImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(nint handle);
}
