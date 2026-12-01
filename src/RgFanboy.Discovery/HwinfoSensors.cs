using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;

namespace RGfanboy.Discovery;

[SupportedOSPlatform("windows")]
internal static class HwinfoSensors
{
    private const string MappingName = @"Global\HWiNFO_SENS_SM2";
    private const string MutexName = @"Global\HWiNFO_SM2_MUTEX";

    internal static BoardSnapshot Read() => HwinfoData.Parse(CopySnapshot(), DateTimeOffset.UtcNow);

    private static byte[] CopySnapshot()
    {
        using var mapping = MemoryMappedFile.OpenExisting(MappingName, MemoryMappedFileRights.Read);
        using var view = mapping.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);

        if (!Mutex.TryOpenExisting(MutexName, out Mutex? mutex))
            throw new InvalidDataException("The HWiNFO snapshot lock is unavailable. Check that Sensors is open.");

        using (mutex)
        {
            try
            {
                if (!mutex.WaitOne(250))
                    throw new InvalidDataException("HWiNFO sensor data is busy. Try sampling again.");
            }
            catch (AbandonedMutexException error)
            {
                mutex.ReleaseMutex();
                throw new InvalidDataException("HWiNFO stopped while updating its sensor data.", error);
            }

            try
            {
                var header = new byte[HwinfoData.HeaderSize];
                ReadBytes(view, header);
                var snapshot = new byte[HwinfoData.SnapshotSize(header, view.Capacity)];
                ReadBytes(view, snapshot);
                return snapshot;
            }
            finally
            {
                mutex.ReleaseMutex();
            }
        }
    }

    private static void ReadBytes(MemoryMappedViewAccessor view, byte[] destination)
    {
        if (view.Capacity < destination.Length || view.ReadArray(0, destination, 0, destination.Length) != destination.Length)
            throw new InvalidDataException("The HWiNFO sensor snapshot is incomplete.");
    }
}
