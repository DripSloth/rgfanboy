using System.Text.Json;
using RGfanboy.Discovery;

internal static class RgbTests
{
    internal static void Run()
    {
        Check(RgbCommandOptions.Parse(["rgb", "set", "jaf", "#1234AB"]) ==
            new RgbCommandOptions("JAF", 0xAB3412), "parse and normalise RGB input");
        Check(RgbCommandOptions.Parse(["rgb", "set", "JAF", "12345"]) is null, "reject short colours");
        Check(RgbCommandOptions.Parse(["rgb", "set", "JAF", "12 456"]) is null, "reject malformed colours");
        Check(RgbCommandOptions.Parse(["rgb", "set", "all", "FFFFFF"]) is null, "require a single header");
        Check(RgbCommandOptions.Parse(["rgb", "list"]) == new RgbCommandOptions(null, 0), "list options");

        byte[] before = new byte[761];
        Array.Fill(before, (byte)0xC7);
        before[0] = 0x50;
        before[289] = 1;

        foreach (var (name, offset) in new[] { ("JARGB 1", 1), ("JARGB 2", 17), ("JARGB 3", 33), ("JAF", 49) })
        {
            byte[] after = MsiLightingReport.WithOutputs(before, [new(name, 0xAB3412)]);
            Check(after.AsSpan(offset, 4).SequenceEqual(new byte[] { 2, 0x12, 0x34, 0xAB }), $"{name} solid RGB record");
            Check(after.AsSpan(0, offset).SequenceEqual(before.AsSpan(0, offset)) &&
                after.AsSpan(offset + 16, 289 - (offset + 16)).SequenceEqual(before.AsSpan(offset + 16, 289 - (offset + 16))),
                $"{name} preserves every other record");
            Check(after[offset + 13] == 0xC4 && after[offset + 14] == 0x77 && after[offset + 15] == 0xC7,
                $"{name} uses one colour at full brightness and clears Select All");
            Check(after.AsSpan(289).IndexOfAnyExcept((byte)0) == -1, $"{name} clears the store flag and zero-pads the HID buffer");
            Check(MsiLightingReport.HasOutput(after, new(name, 0xAB3412)), $"{name} matches readback");
            Check(!MsiLightingReport.HasOutput(after, new(name, 0xAB3411)), $"{name} rejects incorrect readback");
        }

        var off = MsiLightingReport.WithOutputs(before, [new("JAF", 0)]);
        Check(off[49] == 0 && MsiLightingReport.HasOutput(off, new("JAF", 0)), "black turns the selected zone off");
        Check(before[49] == 0xC7 && before[289] == 1, "encoding doesn't mutate original configuration");
        Reject<ArgumentException>(() => MsiLightingReport.WithOutputs(before, [new("unknown", 0)]));
        Reject<InvalidDataException>(() => MsiLightingReport.WithOutputs(before[..289], [new("JAF", 0)]));
        Reject<InvalidDataException>(() => MsiLightingReport.WithOutputs(new byte[761], [new("JAF", 0)]));

        var fade = new LightingEffect(LightingPattern.Crossfade, 0x0000FF, 0xFF0000, 8);
        Check(fade.ColourAt(0) == 0x0000FF && fade.ColourAt(4) == 0xFF0000 && fade.ColourAt(8) == 0x0000FF,
            "crossfade uses a repeating shared clock");
        Check((fade with { Pattern = LightingPattern.Alternate }).ColourAt(4) == 0xFF0000, "alternate switches at half cycle");
        Check((fade with { Pattern = LightingPattern.Breathing }).ColourAt(4) == 20, "breathing scales brightness");
        Check((fade with { Pattern = LightingPattern.Rainbow, PeriodSeconds = 6 }).ColourAt(2) == 0x00FF00,
            "rainbow traverses the expected colour stops");
        uint colour = fade.ColourAt(2);
        byte[] grouped = MsiLightingReport.WithOutputs(before, [new("JAF", colour), new("JARGB 3", colour)]);
        Check(MsiLightingReport.HasOutput(grouped, new("JAF", colour)) && MsiLightingReport.HasOutput(grouped, new("JARGB 3", colour)),
            "grouped frame updates both headers in one report");
        Check(grouped.AsSpan(1, 32).SequenceEqual(before.AsSpan(1, 32)), "grouped frame preserves both unrelated headers");

        var play = new LightingPlayback();
        TimeSpan Zero = TimeSpan.Zero;
        var solid = fade with { Pattern = LightingPattern.Solid, Primary = 0x112233 };
        play.Set([("JAF", fade), ("JARGB 3", fade)], Zero);
        var initial = play.Frame(Zero);
        Check(initial.Length == 2 && initial[0].Colour == initial[1].Colour, "group effects start in phase");
        Check(play.Confirm(initial).Count == 2 && play.HasSoftwareEffects, "persist each accepted effect once");
        var animated = play.Frame(TimeSpan.FromSeconds(2));
        Check(play.Confirm(animated).Count == 0, "animated frames do not resave settings");

        play.Set([("JAF", solid)], TimeSpan.FromSeconds(3));
        var writing = play.Frame(TimeSpan.FromSeconds(3));
        var latest = solid with { Primary = 0x7799AA };
        play.Set([("JAF", latest)], TimeSpan.FromSeconds(3.05));
        play.Confirm(writing);
        var next = play.Frame(TimeSpan.FromSeconds(4));
        Check(next.Single(item => item.Header == "JAF").Colour == latest.Primary, "a newer solid colour survives in-flight write completion");
        Check(next.Single(item => item.Header == "JARGB 3").Colour == fade.ColourAt(4), "one header changes while the other keeps its effect phase");
        Check(play.Confirm(next)["JAF"] == latest && play.PatternFor("JAF") is null && play.HasSoftwareEffects,
            "a confirmed solid colour needs no ongoing work");
        play.StopSoftwareEffects();
        Check(!play.HasWork && play.ColourFor("JARGB 3") == fade.ColourAt(4), "stopping effects holds the last confirmed colour");
        play.Set([("JAF", latest)], TimeSpan.FromSeconds(5));
        Check(play.Frame(TimeSpan.FromSeconds(5)).Length == 1, "explicitly picking the same colour reasserts it");

        var boardBreathing = new LightingEffect(LightingPattern.BoardBreathing, 0x503010, 0, 6, LightingSpeed.Fast);
        var boardRing = new LightingEffect(LightingPattern.BoardColourRing, 0, 0, 6, LightingSpeed.Medium);
        var native = new LightingPlayback();
        native.Set([("JAF", boardBreathing), ("JARGB 3", boardRing)], Zero);
        Check(native.HasWork && !native.HasSoftwareEffects, "board modes queue without requesting background software frames");
        var nativeFrame = native.Frame(Zero);
        var breathing = nativeFrame.Single(entry => entry.Header == "JAF").Output;
        var ring = nativeFrame.Single(entry => entry.Header == "JARGB 3").Output;
        byte[] combined = MsiLightingReport.WithOutputs(before, [breathing, ring]);
        Check(combined.AsSpan(49, 4).SequenceEqual(new byte[] { 4, 0x10, 0x30, 0x50 }) &&
            combined[49 + 13] == 0xC4 && combined[49 + 14] == 0x76, "native breathing record, colour and speed");
        Check(combined[33] == 5 && combined.AsSpan(34, 12).SequenceEqual(before.AsSpan(34, 12)) &&
            combined[33 + 13] == 0xC7 && combined[33 + 14] == 0x55, "native colour ring uses the generated palette at the selected speed");
        Check(combined[48] == before[48] && combined[64] == before[64] &&
            combined.AsSpan(1, 32).SequenceEqual(before.AsSpan(1, 32)) &&
            combined.AsSpan(65, 224).SequenceEqual(before.AsSpan(65, 224)),
            "hardware modes preserve cycle values, all untargeted records and all other protocol fields");
        Check(combined.AsSpan(289).IndexOfAnyExcept((byte)0) == -1, "hardware modes never set the store flag");
        Check(MsiLightingReport.HasOutput(combined, breathing) && MsiLightingReport.HasOutput(combined, ring) &&
            !MsiLightingReport.HasOutput(combined, ring with { Speed = LightingSpeed.Fast }) &&
            !MsiLightingReport.HasOutput(combined, breathing with { Colour = 0x503011 }),
            "native readback verifies mode, palette, colour and speed");
        Reject<ArgumentException>(() => MsiLightingReport.WithOutputs(before, [ring with { Speed = (LightingSpeed)3 }]));
        Reject<ArgumentException>(() => MsiLightingReport.WithOutputs(before, [ring with { Pattern = LightingPattern.Crossfade }]));
        Check(native.Confirm(nativeFrame).Count == 2 && !native.HasWork && native.HasBoardEffects &&
            native.Frame(TimeSpan.FromSeconds(30)).Length == 0, "confirmed hardware modes release the writer and remain visible");
        native.Set([("JARGB 2", fade)], TimeSpan.FromSeconds(30));
        var softwareFrame = native.Frame(TimeSpan.FromSeconds(31));
        Check(softwareFrame is [{ Header: "JARGB 2", Output.Pattern: LightingPattern.Solid }],
            "an ongoing software effect leaves native headers out of subsequent reports");
        native.StopSoftwareEffects();
        Check(!native.HasWork && native.PatternFor("JAF") == LightingPattern.BoardBreathing &&
            native.PatternFor("JARGB 3") == LightingPattern.BoardColourRing, "stopping the software timeline leaves board effects active");
        native.Set([("JAF", solid)], TimeSpan.FromSeconds(32));
        native.Confirm(native.Frame(TimeSpan.FromSeconds(32)));
        Check(native.PatternFor("JAF") is null && native.PatternFor("JARGB 3") == LightingPattern.BoardColourRing,
            "a solid edit replaces only the selected autonomous effect");
        Check(JsonSerializer.Deserialize<LightingEffect>("""{"Pattern":2,"Primary":255,"Secondary":0,"PeriodSeconds":6}""")
            is { Pattern: LightingPattern.Crossfade, BoardSpeed: LightingSpeed.Medium, BrightnessPercent: 100, OpacityPercent: 100 },
            "previously saved software effects load at full brightness and opacity");
        var dimmed = fade with { BrightnessPercent = 50, OpacityPercent = 40 };
        Check(dimmed.ColourAt(0) == 0x000033 && dimmed.ColourAt(4) == 0x330000,
            "levels scale both colours of software effects");
        Check((dimmed with { Pattern = LightingPattern.Solid, Primary = 0xFA6432 }).ColourAt(0) == 0x32140A,
            "solid playback sends dimmed RGB channels in the original byte order");
        Check((boardBreathing with { OpacityPercent = 0 }).ColourAt(0) == 0,
            "zero opacity sends black for board breathing");
        Check(JsonSerializer.Deserialize<LightingEffect>(JsonSerializer.Serialize(dimmed)) == dimmed,
            "saved lighting effects round-trip brightness and opacity");

        VerifyWriteReadback(before, fade);
        Console.WriteLine("75 RGB integration checks passed.");
    }

    private static void VerifyWriteReadback(byte[] baseline, LightingEffect fade)
    {
        byte[] readback = baseline;
        byte[] sent = [];
        int writes = 0;
        int readsUntilApplied = 2;
        List<int> waits = [];
        var session = new MsiLightingWriteSession(() =>
        {
            if (sent.Length != 0 && readsUntilApplied == 0)
                readback = sent;
            if (readsUntilApplied > 0 && sent.Length != 0)
                readsUntilApplied--;
            return readback;
        }, report =>
        {
            sent = report;
            writes++;
        }, waits.Add);
        var playback = new LightingPlayback();
        playback.Set([("JAF", fade), ("JARGB 3", fade)], TimeSpan.Zero);
        var start = playback.Frame(TimeSpan.Zero);
        Check(session.TryWrite(start.Select(entry => entry.Output).ToArray(), playback: true),
            "a delayed feature response confirms the whole grouped frame");
        Check(waits.SequenceEqual(new[] { 8, 16 }) && writes == 1,
            "a delayed readback is polled without sending the same frame twice");
        Check(playback.Confirm(start).Count == 2, "a confirmed crossfade is remembered");

        readsUntilApplied = -1;
        var missed = playback.Frame(TimeSpan.FromSeconds(2));
        Check(!session.TryWrite(missed.Select(entry => entry.Output).ToArray(), playback: true),
            "one unconfirmed frame does not stop playback");
        Check(playback.ColourFor("JAF") == start[0].Colour && playback.HasSoftwareEffects,
            "an unconfirmed frame retains the last confirmed output and both timelines");

        readsUntilApplied = 0;
        var resumed = playback.Frame(TimeSpan.FromSeconds(3));
        Check(resumed.Length == 2 && resumed.All(entry => entry.Colour == fade.ColourAt(3)) &&
            session.TryWrite(resumed.Select(entry => entry.Output).ToArray(), playback: true),
            "the next grouped frame resumes at the same current phase on both headers");
        Check(playback.Confirm(resumed).Count == 0 && sent[289] == 0,
            "resuming does not rewrite preferences or request a flash store");

        readsUntilApplied = -1;
        var pending = playback.Frame(TimeSpan.FromSeconds(4)).Select(entry => entry.Output).ToArray();
        Check(Enumerable.Range(0, 5).All(_ => !session.TryWrite(pending, playback: true)),
            "a confirmed write resets the consecutive miss limit");
        Reject<IOException>(() => session.TryWrite(pending, playback: true));
        Reject<IOException>(() => session.TryWrite([new("JAF", 0x112233)]));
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
