using System.Text.Json;
using RGfanboy.Discovery;

namespace RGfanboy_Desktop;

internal sealed record DesktopPreferences
{
    public int Theme { get; init; }
    public Dictionary<string, string> LightingNames { get; init; } = [];
    public string[] Swatches { get; init; } = [];
    public Dictionary<string, LightingEffect> AppliedLighting { get; init; } = [];
    public DisplayProgram? Display { get; init; }
    public bool ResumeDisplay { get; init; }
    public SavedCooling? Cooling { get; init; }
}

internal sealed record SavedCooling(string? Preset, FanCurve.Point[] Points);

internal sealed class DesktopPreferenceStore
{
    private readonly string directory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RGfanboy");
    private string PathName => Path.Combine(directory, "appearance.json");

    internal DesktopPreferences Read() => ReadAt(PathName, allowMissing: true);

    internal static DesktopPreferences ReadAt(string path, bool allowMissing = false)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (file.Length > 64 * 1024)
                throw new InvalidDataException("The appearance preferences exceed 64 KiB.");
            var settings = JsonSerializer.Deserialize<DesktopPreferences>(file);
            if (settings is null || settings.Theme is < 0 or > 2 || settings.LightingNames is null ||
                settings.Swatches is null || settings.Swatches.Length > 12 ||
                settings.LightingNames.Values.Any(name => string.IsNullOrWhiteSpace(name) || name.Length > 48) ||
                settings.AppliedLighting is null || settings.AppliedLighting.Any(pair =>
                    !MsiLightingReport.HeaderNames.Contains(pair.Key) || pair.Value is null ||
                    !Enum.IsDefined(pair.Value.Pattern) || pair.Value.Primary > 0xFFFFFF || pair.Value.Secondary > 0xFFFFFF ||
                    !Enum.IsDefined(pair.Value.BoardSpeed) || pair.Value.PeriodSeconds is < 2 or > 60 ||
                    pair.Value.BrightnessPercent is < 0 or > 100 || pair.Value.OpacityPercent is < 0 or > 100) ||
                settings.Display is { } display && (!ValidLayout(display.First) ||
                    display.Alternate is { } alternate && (!ValidLayout(alternate) || display.IntervalSeconds is < 4 or > 600)) ||
                settings.Cooling is { Points: null })
                throw new InvalidDataException("The appearance preferences contain invalid settings.");
            return settings;
        }
        catch (Exception error) when (allowMissing && error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new DesktopPreferences();
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("The appearance preferences could not be read.", error);
        }
    }

    private static bool ValidLayout(DisplayLayout? layout) =>
        layout is not null && Enum.IsDefined(layout.Temperature) && Enum.IsDefined(layout.Tachometer) && Enum.IsDefined(layout.Ring);

    internal DesktopPreferences Save(Func<DesktopPreferences, DesktopPreferences> change)
    {
        Directory.CreateDirectory(directory);
        using var writeLock = new FileStream(Path.Combine(directory, ".appearance.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var updated = change(Read());
        WriteAt(PathName, updated);
        return updated;
    }

    internal static void WriteAt(string path, DesktopPreferences settings)
    {
        string directory = Path.GetDirectoryName(path)!;
        string staging = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(staging, JsonSerializer.Serialize(settings));
            File.Move(staging, path, overwrite: true);
        }
        finally
        {
            File.Delete(staging);
        }
    }
}
