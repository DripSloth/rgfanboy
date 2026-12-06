namespace RGfanboy.Discovery;

internal readonly record struct LightingFrameEntry(string Header, uint Colour, LightingEffect Effect, TimeSpan Started)
{
    internal MsiLightingOutput Output =>
        new(Header, Colour, Effect.RunsOnBoard ? Effect.Pattern : LightingPattern.Solid, Effect.BoardSpeed);
}

internal sealed class LightingPlayback
{
    private sealed record Cue(LightingEffect Effect, TimeSpan Started, bool Applied = false);

    private readonly Dictionary<string, Cue> cues = [];
    private readonly Dictionary<string, uint> confirmed = [];
    private readonly Dictionary<string, LightingEffect> applied = [];

    internal bool HasSoftwareEffects => cues.Values.Any(cue => cue.Effect.RequiresFrames);
    internal bool HasBoardEffects => applied.Values.Any(effect => effect.RunsOnBoard);
    internal bool HasWork => cues.Count != 0;
    internal LightingPattern? PatternFor(string header) => cues.GetValueOrDefault(header)?.Effect.Pattern ??
        (applied.TryGetValue(header, out var effect) && effect.RunsOnBoard ? effect.Pattern : null);
    internal bool SoftwareEffectFor(string header) => cues.GetValueOrDefault(header)?.Effect.RequiresFrames == true;
    internal uint? ColourFor(string header) => confirmed.TryGetValue(header, out uint colour) ? colour : null;

    internal void Set(IReadOnlyList<(string Header, LightingEffect Effect)> targets, TimeSpan now)
    {
        foreach (var (header, effect) in targets)
            cues[header] = new(effect, now);
    }

    internal LightingFrameEntry[] Frame(TimeSpan now)
    {
        var frame = new List<LightingFrameEntry>(cues.Count);
        foreach (var (header, cue) in cues)
        {
            uint colour = cue.Effect.ColourAt((now - cue.Started).TotalSeconds);
            // Explicit solid selections also reassert the colour after an external change.
            if (!cue.Applied || ColourFor(header) != colour)
                frame.Add(new(header, colour, cue.Effect, cue.Started));
        }
        return frame.ToArray();
    }

    internal Dictionary<string, LightingEffect> Confirm(IReadOnlyList<LightingFrameEntry> frame)
    {
        Dictionary<string, LightingEffect> changes = [];
        foreach (var (header, colour, effect, started) in frame)
        {
            confirmed[header] = colour;
            if (applied.GetValueOrDefault(header) != effect)
                changes[header] = applied[header] = effect;
            if (cues.TryGetValue(header, out var cue) && cue.Started == started && cue.Effect == effect)
            {
                if (!effect.RequiresFrames)
                    cues.Remove(header);
                else if (!cue.Applied)
                    cues[header] = cue with { Applied = true };
            }
        }
        return changes;
    }

    internal void StopSoftwareEffects()
    {
        foreach (string header in cues.Keys.ToArray())
        {
            if (cues[header].Effect.RequiresFrames)
                cues.Remove(header);
        }
    }

    internal void Clear()
    {
        cues.Clear();
        confirmed.Clear();
        applied.Clear();
    }
}
