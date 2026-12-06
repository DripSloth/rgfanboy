using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Xml.Linq;

namespace RGfanboy_Desktop;

internal static class WindowsSignIn
{
    internal static void SetEnabled(bool enabled)
    {
        using var identity = WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? throw new InvalidOperationException("Windows did not report the current user SID.");
        string taskName = $"RGfanboy ({sid})";
        var type = Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!;
        object service = Activator.CreateInstance(type)!;
        object? root = null;
        try
        {
            ((dynamic)service).Connect();
            root = ((dynamic)service).GetFolder("\\");
            if (enabled)
            {
                string path = Environment.ProcessPath ?? throw new InvalidOperationException("The application path is unavailable.");
                if (!string.Equals(Path.GetFileName(path), "RGfanboy.exe", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Open RGfanboy.exe to enable sign-in startup.");
                const int CreateOrUpdate = 6;
                const int InteractiveToken = 3;
                object task = ((dynamic)root).RegisterTask(taskName, BuildTask(sid, path).ToString(),
                    CreateOrUpdate, sid, null, InteractiveToken, null);
                Marshal.ReleaseComObject(task);
            }
            else
            {
                try
                {
                    ((dynamic)root).DeleteTask(taskName, 0);
                }
                catch (COMException error) when (error.HResult == unchecked((int)0x80070002))
                {
                    // The sign-in task is already absent.
                }
            }
        }
        finally
        {
            if (root is not null)
                Marshal.ReleaseComObject(root);
            Marshal.ReleaseComObject(service);
        }
    }

    internal static XElement BuildTask(string sid, string path)
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        return new XElement(ns + "Task", new XAttribute("version", "1.2"),
            new XElement(ns + "Triggers",
                new XElement(ns + "LogonTrigger", new XElement(ns + "UserId", sid), new XElement(ns + "Delay", "PT10S"))),
            new XElement(ns + "Principals",
                new XElement(ns + "Principal", new XAttribute("id", "User"),
                    new XElement(ns + "UserId", sid), new XElement(ns + "LogonType", "InteractiveToken"),
                    new XElement(ns + "RunLevel", "HighestAvailable"))),
            new XElement(ns + "Settings",
                new XElement(ns + "MultipleInstancesPolicy", "IgnoreNew"),
                new XElement(ns + "DisallowStartIfOnBatteries", false),
                new XElement(ns + "StopIfGoingOnBatteries", false),
                new XElement(ns + "ExecutionTimeLimit", "PT0S")),
            new XElement(ns + "Actions", new XAttribute("Context", "User"),
                new XElement(ns + "Exec", new XElement(ns + "Command", path),
                    new XElement(ns + "Arguments", "--start-in-tray"),
                    new XElement(ns + "WorkingDirectory", Path.GetDirectoryName(path)))));
    }
}
