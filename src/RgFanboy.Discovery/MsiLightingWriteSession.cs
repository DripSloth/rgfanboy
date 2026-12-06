namespace RGfanboy.Discovery;

internal sealed class MsiLightingWriteSession(Func<byte[]> read, Action<byte[]> send, Action<int> waitMilliseconds)
{
    // Allow the feature report to catch up without submitting the same write again.
    private static readonly int[] ReadbackDelays = [8, 16, 32];
    private const int MaxUnconfirmedFrames = 6;
    private int unconfirmedFrames;

    internal bool TryWrite(IReadOnlyList<MsiLightingOutput> outputs, bool playback = false)
    {
        send(MsiLightingReport.WithOutputs(read(), outputs));
        string? unconfirmed = UnconfirmedHeader();
        foreach (int delay in ReadbackDelays)
        {
            if (unconfirmed is null)
                break;
            waitMilliseconds(delay);
            unconfirmed = UnconfirmedHeader();
        }

        if (unconfirmed is null)
        {
            unconfirmedFrames = 0;
            return true;
        }
        // Keep the last confirmed frame and try the current timeline position next tick.
        if (playback && ++unconfirmedFrames < MaxUnconfirmedFrames)
            return false;

        throw new IOException($"The MSI controller did not confirm the requested setting for {unconfirmed}.");

        string? UnconfirmedHeader()
        {
            var readback = read();
            foreach (var output in outputs)
            {
                if (!MsiLightingReport.HasOutput(readback, output))
                    return output.Header;
            }
            return null;
        }
    }
}
