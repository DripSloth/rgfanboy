using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace RgFanboy.Discovery;

internal sealed class OpenRgbClient : IDisposable
{
    private const uint Protocol = 6;
    private const uint ControllerCount = 0;
    private const uint ControllerData = 1;
    private const uint Acknowledgement = 10;
    private const uint ProtocolVersion = 40;
    private const uint UpdateZoneLeds = 1051;
    private const int Port = 6742;
    private const int MaxPayload = 1024 * 1024;
    private readonly TcpClient client;
    private readonly NetworkStream stream;

    private OpenRgbClient(TcpClient client)
    {
        this.client = client;
        stream = client.GetStream();
        stream.WriteTimeout = 5000;
    }

    internal static OpenRgbClient Connect()
    {
        var client = new TcpClient(AddressFamily.InterNetwork);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            client.ConnectAsync(IPAddress.Loopback, Port, timeout.Token).AsTask().GetAwaiter().GetResult();
            var sdk = new OpenRgbClient(client);
            sdk.Send(0, ProtocolVersion, UInt32(Protocol));
            byte[] response = sdk.Receive(0, ProtocolVersion);
            if (response.Length != 4 || BinaryPrimitives.ReadUInt32LittleEndian(response) < Protocol)
                throw new InvalidOperationException("RGB commands require an OpenRGB server with SDK protocol 6 support.");
            return sdk;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    internal OpenRgbDevice FindMotherboard()
    {
        Send(0, ControllerCount, []);
        byte[] reply = Receive(0, ControllerCount);
        if (reply.Length < 4)
            throw new InvalidDataException("OpenRGB returned an incomplete controller list.");

        uint count = BinaryPrimitives.ReadUInt32LittleEndian(reply);
        if (count > 256 || reply.Length != 4 + 4 * count)
            throw new InvalidDataException("OpenRGB returned an invalid SDK v6 controller list.");

        OpenRgbDevice? board = null;
        for (int i = 0; i < count; i++)
        {
            uint deviceId = BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(4 + 4 * i));
            var candidate = ReadMotherboard(deviceId);
            if (candidate is null)
                continue;
            if (board is not null)
                throw new InvalidOperationException("OpenRGB returned more than one matching MSI MYSTIC LIGHT controller.");
            board = candidate;
        }

        return board ?? throw new InvalidOperationException(
            "The MSI MYSTIC LIGHT controller (0DB0:0076) is unavailable. Wait for OpenRGB device detection and check that the controller is enabled.");
    }

    internal void SetColour(OpenRgbDevice board, OpenRgbZone zone, uint colour)
    {
        uint[] colours = new uint[zone.Colours.Length];
        Array.Fill(colours, colour);
        Send(board.Id, UpdateZoneLeds, ZoneUpdate(zone.Index, colours));
        Receive(board.Id, UpdateZoneLeds, waitForAck: true);

        var updated = ReadMotherboard(board.Id) ?? throw new InvalidOperationException(
            "The MSI controller changed after the RGB request. The result could not be confirmed.");
        var updatedZone = updated.GetWritableZone(zone.Name);
        if (updatedZone.Index != zone.Index || !updatedZone.Colours.AsSpan().SequenceEqual(colours))
            throw new InvalidOperationException("The OpenRGB colour readback differs from the requested values.");
    }

    private OpenRgbDevice? ReadMotherboard(uint deviceId)
    {
        Send(deviceId, ControllerData, UInt32(Protocol));
        return OpenRgbDevice.Parse(deviceId, Receive(deviceId, ControllerData));
    }

    internal static byte[] ZoneUpdate(int index, ReadOnlySpan<uint> colours)
    {
        var payload = new byte[10 + 4 * colours.Length];
        BinaryPrimitives.WriteInt32LittleEndian(payload, payload.Length);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(4), index);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(8), checked((ushort)colours.Length));
        for (int i = 0; i < colours.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(10 + 4 * i), colours[i]);
        return payload;
    }

    private void Send(uint deviceId, uint packetId, ReadOnlySpan<byte> payload)
    {
        Span<byte> header = stackalloc byte[16];
        "ORGB"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], deviceId);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], packetId);
        BinaryPrimitives.WriteInt32LittleEndian(header[12..], payload.Length);
        stream.Write(header);
        stream.Write(payload);
    }

    private byte[] Receive(uint deviceId, uint packetId, bool waitForAck = false)
    {
        // The server can interleave detection notifications and acknowledgements with replies.
        var deadline = Environment.TickCount64 + 5000;
        Span<byte> header = stackalloc byte[16];
        while (Environment.TickCount64 < deadline)
        {
            ReadFrameBytes(header, deadline);
            uint replyDevice = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
            uint reply = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
            int size = BinaryPrimitives.ReadInt32LittleEndian(header[12..]);
            if (!header[..4].SequenceEqual("ORGB"u8) || size is < 0 or > MaxPayload)
                throw new InvalidDataException("The OpenRGB SDK sent an invalid packet header.");

            byte[] payload = new byte[size];
            ReadFrameBytes(payload, deadline);
            if (replyDevice != deviceId)
                continue;

            if (reply == Acknowledgement && payload.Length == 8 &&
                BinaryPrimitives.ReadUInt32LittleEndian(payload) == packetId)
            {
                uint status = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4));
                if (status != 0)
                    throw new InvalidOperationException($"OpenRGB rejected SDK request {packetId} with status {status}.");
                if (waitForAck)
                    return payload;
            }

            if (!waitForAck && reply == packetId)
                return payload;
        }

        throw new IOException("Timed out waiting for the OpenRGB SDK response.");
    }

    private void ReadFrameBytes(Span<byte> bytes, long deadline)
    {
        while (!bytes.IsEmpty)
        {
            long remaining = deadline - Environment.TickCount64;
            if (remaining <= 0)
                throw new IOException("Timed out waiting for the OpenRGB SDK response.");
            stream.ReadTimeout = (int)remaining;
            int received = stream.Read(bytes);
            if (received == 0)
                throw new IOException("The OpenRGB SDK server closed the connection.");
            bytes = bytes[received..];
        }
    }

    private static byte[] UInt32(uint value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }

    public void Dispose() => client.Dispose();
}
