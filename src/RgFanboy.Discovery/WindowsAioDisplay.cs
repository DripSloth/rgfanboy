namespace RgFanboy.Discovery;

internal sealed record AioDisplayInfo(ushort Version, ushort UsagePage, ushort Usage, ushort InputLength,
    ushort OutputLength, ushort FeatureLength)
{
    internal const string ProductName = "MLQ-Core-Nex-Digital-WH";
    internal bool SupportsWrites =>
        Version == 0x1003 && UsagePage == 0x00FF && Usage == 1 && OutputLength == DisplayFrame.ReportLength;
}

internal sealed class WindowsAioDisplay : IDisposable
{
    private readonly FileStream stream;

    private WindowsAioDisplay(FileStream stream) => this.stream = stream;

    internal static AioDisplayInfo Inspect() => Find().Info;

    internal static WindowsAioDisplay Open()
    {
        var (path, info) = Find();
        if (!info.SupportsWrites)
            throw new InvalidOperationException("The Cooler Master display firmware or HID output report does not match the verified device.");

        var write = WindowsHid.Open(path, WindowsHid.WriteAccess, 0, WindowsHid.Overlapped, "the Cooler Master display");
        try
        {
            if (ToDisplayInfo(WindowsHid.Describe(write)) != info)
                throw new InvalidOperationException("The Cooler Master display changed before the write handle was opened.");
            return new WindowsAioDisplay(new FileStream(write, FileAccess.Write, bufferSize: 0, isAsync: true));
        }
        catch
        {
            write.Dispose();
            throw;
        }
    }

    internal void Write(DisplayFrame frame, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            stream.WriteAsync(frame.Encode(), timeout.Token).AsTask().GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new IOException("Timed out writing the Cooler Master display report.");
        }
    }

    public void Dispose() => stream.Dispose();

    private static (string Path, AioDisplayInfo Info) Find()
    {
        var (path, info) = WindowsHid.Find(0x2516, 0x0234, AioDisplayInfo.ProductName, 0x00FF, 1);
        return (path, ToDisplayInfo(info));
    }

    private static AioDisplayInfo ToDisplayInfo(HidCollection info)
    {
        if (info.Vendor != 0x2516 || info.Product != 0x0234 || info.Name != AioDisplayInfo.ProductName)
            throw new InvalidOperationException("The Cooler Master HID device no longer matches its expected identity.");
        return new(info.Version, info.UsagePage, info.Usage, info.InputLength, info.OutputLength, info.FeatureLength);
    }
}