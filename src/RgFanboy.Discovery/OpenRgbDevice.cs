using System.Text;

namespace RgFanboy.Discovery;

internal sealed record OpenRgbZone(int Index, string Name, int Maximum, uint[] Colours);

internal sealed record OpenRgbDevice(uint Id, bool DirectMode, OpenRgbZone[] Zones)
{
    internal const string Name = "MSI MYSTIC LIGHT";
    internal static readonly string[] HeaderNames = ["JAF", "JARGB 1", "JARGB 2", "JARGB 3"];

    internal OpenRgbZone GetWritableZone(string name)
    {
        var matches = Zones.Where(zone => zone.Name == name).ToArray();
        if (matches.Length != 1 || matches[0].Index != Array.IndexOf(HeaderNames, name))
            throw new InvalidOperationException($"OpenRGB must expose {name} at its factory zone position. Keep the factory zone names.");
        if (!DirectMode)
            throw new InvalidOperationException("Select Direct mode for MSI MYSTIC LIGHT in OpenRGB.");

        var zone = matches[0];
        if (zone.Colours.Length == 0)
            throw new InvalidOperationException($"{name} has zero configured LEDs. Set its LED count in OpenRGB first.");
        return zone;
    }

    internal static OpenRgbDevice? Parse(uint id, byte[] payload)
    {
        try
        {
            using var bytes = new MemoryStream(payload, writable: false);
            using var data = new BinaryReader(bytes, Encoding.UTF8);
            if (data.ReadInt32() != payload.Length)
                throw new InvalidDataException("The OpenRGB controller data length is invalid.");

            int type = data.ReadInt32();
            string name = ReadString();
            string vendor = ReadString();
            string description = ReadString();
            ReadString(); // Firmware version
            ReadString(); // Serial number
            string location = ReadString();
            if (type != 0 || name != Name || vendor != "MSI" || description != "MSI Mystic Light Device (761-byte)" ||
                !location.Contains("HID#VID_0DB0&PID_0076#", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            int modeCount = data.ReadUInt16();
            int activeMode = data.ReadInt32();
            bool directMode = false;
            for (int index = 0; index < modeCount; index++)
            {
                string mode = ReadMode();
                directMode |= index == activeMode && mode == "Direct";
            }

            var zones = new OpenRgbZone[data.ReadUInt16()];
            for (int index = 0; index < zones.Length; index++)
            {
                string zoneName = ReadString();
                data.ReadInt32(); // Zone type
                int minimum = data.ReadInt32();
                int maximum = data.ReadInt32();
                int count = data.ReadInt32();
                if (minimum < 0 || maximum > 240 || count < minimum || count > maximum)
                    throw new InvalidDataException("The MSI controller reported an invalid zone LED count.");

                Skip(data.ReadUInt16()); // Zone matrix
                int segments = data.ReadUInt16();
                for (int segment = 0; segment < segments; segment++)
                {
                    ReadString();
                    Skip(12); // Segment type, start index and count
                    Skip(data.ReadUInt16()); // Segment matrix
                    data.ReadUInt32(); // Segment flags
                }

                Skip(8); // Zone flags and active mode
                int zoneModes = data.ReadUInt16();
                for (int mode = 0; mode < zoneModes; mode++)
                    ReadMode();
                ReadString(); // Zone display name
                zones[index] = new OpenRgbZone(index, zoneName, maximum, new uint[count]);
            }

            int ledCount = data.ReadUInt16();
            for (int led = 0; led < ledCount; led++)
                ReadString();

            int colourCount = data.ReadUInt16();
            if (ledCount != colourCount || colourCount != zones.Sum(zone => zone.Colours.Length))
                throw new InvalidDataException("OpenRGB returned inconsistent MSI zone and colour counts.");

            foreach (var zone in zones)
                for (int led = 0; led < zone.Colours.Length; led++)
                    zone.Colours[led] = data.ReadUInt32();

            int displayNames = data.ReadUInt16();
            for (int led = 0; led < displayNames; led++)
                ReadString();
            data.ReadUInt32(); // Device flags
            ReadString(); // Device display name
            Skip(data.ReadInt32()); // Device configuration
            if (bytes.Position != bytes.Length)
                throw new InvalidDataException("Unexpected data at the end of the OpenRGB controller descriptor.");

            return new OpenRgbDevice(id, directMode, zones);

            string ReadString()
            {
                int length = data.ReadUInt16();
                byte[] value = data.ReadBytes(length);
                if (value.Length != length || length == 0 || value[^1] != 0)
                    throw new InvalidDataException("OpenRGB returned a malformed controller string.");
                return Encoding.UTF8.GetString(value.AsSpan(0, length - 1));
            }

            string ReadMode()
            {
                string mode = ReadString();
                Skip(44); // The eleven 32-bit fields in the SDK v6 mode record
                Skip(data.ReadUInt16() * 4);
                return mode;
            }

            void Skip(int length)
            {
                if (length < 0 || length > bytes.Length - bytes.Position)
                    throw new InvalidDataException("OpenRGB returned an invalid descriptor field length.");
                bytes.Position += length;
            }
        }
        catch (EndOfStreamException error)
        {
            throw new InvalidDataException("The OpenRGB controller descriptor is incomplete.", error);
        }
    }
}
