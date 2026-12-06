using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace RGfanboy_Desktop;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is [WindowsOutputService.Argument])
            return OutputServiceHost.Run();

        // An existing sign-in task can remain registered while the service owns the outputs.
        if (args.Contains("--start-in-tray") && WindowsOutputService.IsInstalled)
            return 0;

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            new App();
        });
        return 0;
    }
}
