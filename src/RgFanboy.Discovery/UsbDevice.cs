namespace RgFanboy.Discovery;

internal sealed record UsbDevice(string HardwareId, string Service, string Description)
{
    internal static string? HardwareIdFrom(string instanceId)
    {
        const string prefix = @"USB\VID_";
        if (!instanceId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return null;

        int instanceSeparator = instanceId.IndexOf('\\', prefix.Length);
        if (instanceSeparator < 0 ||
            !instanceId.AsSpan(0, instanceSeparator).Contains("&PID_", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return instanceId[..instanceSeparator];
    }
}
