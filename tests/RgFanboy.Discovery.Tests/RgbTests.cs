using System.Text;
using RgFanboy.Discovery;

internal static class RgbTests
{
    internal static void Run()
    {
        var options = RgbCommandOptions.Parse(["rgb", "set", "jaf", "#1234AB"]);
        Check(options == new RgbCommandOptions("JAF", 0xAB3412), "RGB input uses OpenRGB channel order");
        Check(RgbCommandOptions.Parse(["rgb", "set", "JAF", "12345"]) is null, "reject short colours");
        Check(RgbCommandOptions.Parse(["rgb", "set", "JAF", "12 456"]) is null, "reject malformed colours");
        Check(RgbCommandOptions.Parse(["rgb", "set", "all", "FFFFFF"]) is null, "require a single supported header");
        Check(RgbCommandOptions.Parse(["rgb", "list"]) == new RgbCommandOptions(null, 0), "list options");

        var board = OpenRgbDevice.Parse(7, DeviceData())!;
        Check(board.Id == 7 && board.DirectMode, "match the Mystic Light controller and Direct mode");
        Check(board.Zones.Select(zone => zone.Name).SequenceEqual(new[] { "JAF", "JARGB 1" }), "parse zone names");
        Check(board.GetWritableZone("JAF").Colours.SequenceEqual(new uint[] { 0x030201, 0xACA9A0 }), "parse configured colours");
        Reject<InvalidOperationException>(() => board.GetWritableZone("JARGB 1"));
        Check(OpenRgbDevice.Parse(8, DeviceData("VID_2516&PID_0234")) is null, "ignore the cooler's USB controller");
        Reject<InvalidOperationException>(() => OpenRgbDevice.Parse(7, DeviceData(direct: false))!.GetWritableZone("JAF"));
        Reject<InvalidOperationException>(() => OpenRgbDevice.Parse(7, DeviceData(renamed: true))!.GetWritableZone("JAF"));
        var misplaced = board with { Zones = [board.Zones[0] with { Index = 1 }] };
        Reject<InvalidOperationException>(() => misplaced.GetWritableZone("JAF"));
        Reject<InvalidDataException>(() => OpenRgbDevice.Parse(7, DeviceData()[..^1]));
        Reject<InvalidDataException>(() => OpenRgbDevice.Parse(7, DeviceData(reportedColours: 1)));

        byte[] command = OpenRgbClient.ZoneUpdate(3, new uint[] { 0xAB3412, 0xAB3412 });
        Check(command.SequenceEqual(new byte[] { 18, 0, 0, 0, 3, 0, 0, 0, 2, 0, 0x12, 0x34, 0xAB, 0, 0x12, 0x34, 0xAB, 0 }), "encode a zone-only update");
        Console.WriteLine("16 RGB integration checks passed.");
    }

    private static byte[] DeviceData(string hid = "VID_0DB0&PID_0076", bool direct = true, bool renamed = false, ushort reportedColours = 2)
    {
        using var bytes = new MemoryStream();
        using var data = new BinaryWriter(bytes, Encoding.UTF8);
        data.Write(0);
        data.Write(0);
        WriteString("MSI MYSTIC LIGHT");
        WriteString("MSI");
        WriteString("MSI Mystic Light Device (761-byte)");
        WriteString("test firmware");
        WriteString("");
        WriteString("HID: HID#" + hid + "#example");
        data.Write((ushort)1);
        data.Write(0);
        WriteString(direct ? "Direct" : "Static");
        data.Write(32);
        for (int i = 0; i < 9; i++)
            data.Write(0);
        data.Write(1);
        data.Write((ushort)0);
        data.Write((ushort)2);
        WriteZone(renamed ? "Case" : "JAF", 2);
        WriteZone("JARGB 1", 0);
        data.Write((ushort)2);
        WriteString("JAF, LED 1");
        WriteString("JAF, LED 2");
        data.Write(reportedColours);
        data.Write(0x030201u);
        if (reportedColours == 2)
            data.Write(0xACA9A0u);
        data.Write((ushort)0);
        data.Write(0);
        WriteString("");
        data.Write(0);
        bytes.Position = 0;
        data.Write((int)bytes.Length);
        return bytes.ToArray();

        void WriteString(string value)
        {
            byte[] raw = Encoding.UTF8.GetBytes(value);
            data.Write((ushort)(raw.Length + 1));
            data.Write(raw);
            data.Write((byte)0);
        }

        void WriteZone(string name, int count)
        {
            WriteString(name);
            data.Write(1);
            data.Write(0);
            data.Write(240);
            data.Write(count);
            data.Write((ushort)0);
            data.Write((ushort)0);
            data.Write(62u);
            data.Write(-1);
            data.Write((ushort)0);
            WriteString("");
        }
    }

    private static void Check(bool condition, string description)
    {
        if (!condition)
            throw new InvalidOperationException("RGB check failed: " + description);
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }

        throw new InvalidOperationException($"Expected {typeof(T).Name} from RGB validation.");
    }
}
