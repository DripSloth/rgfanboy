using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace RGfanboy_Desktop;

internal static class WindowsOutputService
{
    internal const string Name = "RGfanboyOutput";
    internal const string Argument = "--windows-service";
    private const string DisplayName = "RGfanboy Hardware Output";
    private const string ExecutableName = "RGfanboy.exe";
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier SystemAccount = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly TimeSpan HandoverTimeout = TimeSpan.FromSeconds(75);
    private static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "RGfanboy Service");
    private static string Runtime => Path.Combine(Root, "runtime");
    private static string State => Path.Combine(Root, "outputs.json");
    private static string ErrorLog => Path.Combine(Root, "last-error.txt");
    private static string CommandLine => $"\"{Path.Combine(Runtime, ExecutableName)}\" {Argument}";
    private static string? RegisteredCommand
    {
        get
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{Name}");
            return key?.GetValue("ImagePath") as string;
        }
    }

    internal static bool IsInstalled => string.Equals(RegisteredCommand, CommandLine, StringComparison.OrdinalIgnoreCase);

    internal static string Status()
    {
        uint? status = OutputServiceHost.Query();
        if (status is null)
            return "Disabled";
        RequireOwnRegistration();
        return status switch
        {
            OutputServiceHost.Running => "Running",
            OutputServiceHost.Stopped => "Stopped",
            OutputServiceHost.StopPending => "Stopping",
            _ => "Starting"
        };
    }

    internal static IDisposable Install(DesktopPreferences preferences)
    {
        string source = AppContext.BaseDirectory;
        if (!File.Exists(Path.Combine(source, "coreclr.dll")) || !File.Exists(Path.Combine(source, ExecutableName)))
            throw new InvalidOperationException("Install the service from the self-contained RGfanboy portable build.");

        EnsureProtectedRoot(create: true);
        using var setup = TryLock(".setup.lock") ??
            throw new InvalidOperationException("Another RGfanboy window is changing the service installation.");
        if (OutputServiceHost.Query() is not null)
            throw new InvalidOperationException("A service named RGfanboyOutput already exists.");
        var desktop = TakeDesktopControl(CancellationToken.None);
        bool created = false;
        try
        {
            ClearRuntime();
            Directory.CreateDirectory(Runtime);
            foreach (string file in Directory.EnumerateFiles(source, "*.dll"))
                File.Copy(file, Path.Combine(Runtime, Path.GetFileName(file)));
            foreach (string file in new[] { ExecutableName, "RGfanboy.deps.json", "RGfanboy.runtimeconfig.json" })
                File.Copy(Path.Combine(source, file), Path.Combine(Runtime, file));
            Save(preferences);

            Sc("create", Name, "binPath=", CommandLine, "start=", "auto", "obj=", "LocalSystem", "DisplayName=", DisplayName);
            created = true;
            OutputServiceHost.SetPreshutdownTimeout();
            Sc("description", Name, "Restores saved RGfanboy lighting, AIO telemetry and cooling at Windows boot.");
            Sc("start", Name);
            WaitForStatus(OutputServiceHost.Running);
            return desktop;
        }
        catch (Exception error)
        {
            try
            {
                if (created)
                    StopAndDelete();
                ClearRuntime();
            }
            catch (Exception rollbackError)
            {
                throw new AggregateException("Service setup failed and Windows could not fully roll it back.", error, rollbackError);
            }
            finally
            {
                desktop.Dispose();
            }
            throw;
        }
    }

    internal static void Start()
    {
        RequireOwnRegistration();
        Sc("start", Name);
        WaitForStatus(OutputServiceHost.Running);
    }

    internal static void Remove(bool hasDesktopControl)
    {
        EnsureProtectedRoot();
        using var setup = TryLock(".setup.lock") ??
            throw new InvalidOperationException("Another RGfanboy window is changing the service installation.");
        using var desktop = hasDesktopControl ? null : TakeDesktopControl(CancellationToken.None);
        StopAndDelete();
        ClearRuntime();
        File.Delete(State);
        File.Delete(ErrorLog);
    }

    private static void StopAndDelete()
    {
        RequireOwnRegistration();
        if (OutputServiceHost.Query() != OutputServiceHost.Stopped)
        {
            // The process can fall out of RUNNING between Query and Stop.
            Sc("stop", Name, allowInactive: true);
            WaitForStatus(OutputServiceHost.Stopped);
        }
        Sc("delete", Name);
    }

    private static void WaitForStatus(uint expected)
    {
        long since = Stopwatch.GetTimestamp();
        do
        {
            uint? status = OutputServiceHost.Query();
            if (status == expected)
                return;
            if (status is null || (expected == OutputServiceHost.Running && status == OutputServiceHost.Stopped))
                break;
            Thread.Sleep(200);
        } while (Stopwatch.GetElapsedTime(since) < HandoverTimeout);
        throw new InvalidOperationException(expected == OutputServiceHost.Running
            ? "Windows did not start the RGfanboy service."
            : "Windows did not stop the RGfanboy service in time.");
    }

    private static void Sc(params string[] arguments) => Sc(false, arguments);
    private static void Sc(string command, string name, bool allowInactive) => Sc(allowInactive, [command, name]);

    private static void Sc(bool allowInactive, string[] arguments)
    {
        var options = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true
        };
        foreach (var argument in arguments)
            options.ArgumentList.Add(argument);
        using var process = Process.Start(options) ?? throw new InvalidOperationException("Could not start the Service Controller.");
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0 && !(allowInactive && process.ExitCode == 1062))
            throw new InvalidOperationException(output.Trim());
    }

    private static void RequireOwnRegistration()
    {
        if (!IsInstalled)
            throw new InvalidOperationException("The RGfanboyOutput service points to a different executable.");
    }

    internal static void EnsureProtectedRoot(bool create = false)
    {
        var root = new DirectoryInfo(Root);
        if (create && !root.Exists)
        {
            var security = new DirectorySecurity();
            security.SetOwner(Administrators);
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            foreach (var account in new[] { Administrators, SystemAccount })
                security.AddAccessRule(new FileSystemAccessRule(account, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            root.Create(security);
        }
        // DirectoryInfo.Exists can cache "missing" across the ACL-aware Create call.
        var attributes = File.GetAttributes(root.FullName);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new InvalidOperationException("The RGfanboy service folder must be a local directory.");
        var acl = root.GetAccessControl();
        var owner = acl.GetOwner(typeof(SecurityIdentifier));
        if (!acl.AreAccessRulesProtected || (owner != Administrators && owner != SystemAccount) ||
            acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                .Any(rule => rule.IdentityReference != Administrators && rule.IdentityReference != SystemAccount))
            throw new InvalidOperationException("The RGfanboy service folder must be writable only by administrators and SYSTEM.");
    }

    private static void ClearRuntime()
    {
        if (!Path.Exists(Runtime))
            return;
        var directory = new DirectoryInfo(Runtime);
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("The RGfanboy service runtime folder must be a local directory.");
        var files = directory.GetFiles();
        if (directory.GetDirectories().Length != 0 || files.Any(file =>
            (file.Attributes & FileAttributes.ReparsePoint) != 0 ||
            (file.Extension != ".dll" && file.Name is not (ExecutableName or "RGfanboy.deps.json" or "RGfanboy.runtimeconfig.json"))))
            throw new InvalidOperationException("The RGfanboy service runtime folder contains unexpected files.");
        foreach (var file in files)
            file.Delete();
        directory.Delete();
    }

    internal static IDisposable TakeDesktopControl(CancellationToken cancellation)
    {
        EnsureProtectedRoot();
        FileStream? request = TryLock(".desktop.lock");
        // The service may have its short-lived probe open when the desktop first requests access.
        for (int retry = 0; request is null && retry < 3; retry++)
        {
            if (cancellation.WaitHandle.WaitOne(100))
                cancellation.ThrowIfCancellationRequested();
            request = TryLock(".desktop.lock");
        }
        if (request is null)
            throw new InvalidOperationException("RGfanboy already has a hardware control window in another Windows session.");
        try
        {
            long since = Stopwatch.GetTimestamp();
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                if (TryLock(".hardware.lock") is { } hardware)
                    return new DesktopLease(request, hardware);
                if (Stopwatch.GetElapsedTime(since) >= HandoverTimeout)
                    throw new IOException("The RGfanboy service did not release the hardware in time.");
                cancellation.WaitHandle.WaitOne(200);
            }
        }
        catch
        {
            request.Dispose();
            throw;
        }
    }

    private sealed class DesktopLease(FileStream request, FileStream hardware) : IDisposable
    {
        public void Dispose()
        {
            try { hardware.Dispose(); }
            finally { request.Dispose(); }
        }
    }

    internal static FileStream? TryTakeServiceControl() => TryLock(".hardware.lock");

    internal static bool DesktopRequested()
    {
        using var probe = TryLock(".desktop.lock");
        return probe is null;
    }

    private static FileStream? TryLock(string name)
    {
        try
        {
            return new FileStream(Path.Combine(Root, name), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException error) when ((error.HResult & 0xFFFF) is 32 or 33)
        {
            return null;
        }
    }

    internal static DesktopPreferences Load() => DesktopPreferenceStore.ReadAt(State);
    internal static void Save(DesktopPreferences preferences) => DesktopPreferenceStore.WriteAt(State, WithOutputs(new(), preferences));

    internal static DesktopPreferences WithOutputs(DesktopPreferences personal, DesktopPreferences outputs) => personal with
    {
        AppliedLighting = outputs.AppliedLighting,
        Display = outputs.Display,
        ResumeDisplay = outputs.ResumeDisplay,
        Cooling = outputs.Cooling
    };

    private static readonly object LogGate = new();
    internal static void LogError(string area, Exception error)
    {
        try
        {
            EnsureProtectedRoot();
            lock (LogGate)
                File.WriteAllText(ErrorLog, $"{DateTimeOffset.Now:O} {area}: {error.Message}");
        }
        catch (Exception logError) when (logError is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Trace.WriteLine(error);
            Trace.WriteLine(logError);
        }
    }
}
