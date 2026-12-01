using System.Text.Json;
using System.Text.Json.Serialization;

namespace RGfanboy.Discovery;

internal enum ProfileDisplaySource { Gpu, Hwinfo, PawnIo }
internal enum ProfileRoutine { LoadOnly, Monitor, Lighting, FanCurve, Display }

internal sealed record DesktopProfile(
    int Version, Guid Id, string Name, FanCurve.Point[] Curve, string Header, string Colour,
    ProfileDisplaySource DisplaySource, ProfileRoutine Routine)
{
    internal const int FormatVersion = 1;
    public override string ToString() => Name;
}

internal sealed record ProfileCatalogue(IReadOnlyList<DesktopProfile> Profiles, IReadOnlyList<string> Problems);

internal sealed class DesktopProfileStore(string directory)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerOptions.Web)
    {
        WriteIndented = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter<ProfileDisplaySource>(allowIntegerValues: false),
            new JsonStringEnumConverter<ProfileRoutine>(allowIntegerValues: false) }
    };

    private string ProfilesPath => Path.Combine(directory, "Profiles");
    private string StartupPath => Path.Combine(directory, "startup.json");

    internal ProfileCatalogue ReadCatalogue()
    {
        var profiles = new List<DesktopProfile>();
        var problems = new List<string>();
        if (!Directory.Exists(ProfilesPath))
            return new(profiles, problems);

        foreach (string path in Directory.EnumerateFiles(ProfilesPath, "*.json"))
        {
            string fileName = Path.GetFileName(path);
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out Guid id) || id == Guid.Empty)
                continue;
            try
            {
                profiles.Add(Load(id));
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                problems.Add($"{fileName} · {error.Message}");
            }
        }

        return new(profiles.OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(), problems);
    }

    internal DesktopProfile Load(Guid id)
    {
        var profile = Validate(Read<DesktopProfile>(ProfilePath(id)));
        if (profile.Id != id)
            throw new InvalidDataException("The profile identifier does not match its file.");
        return profile;
    }

    internal DesktopProfile Save(DesktopProfile value)
    {
        var profile = Validate(value);
        using var mutation = LockMutation();
        if (ReadCatalogue().Profiles.Any(other => other.Id != profile.Id &&
            other.Name.Equals(profile.Name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("A profile with that name already exists.");
        }

        Write(ProfilePath(profile.Id), profile);
        return profile;
    }

    internal Guid? ReadStartup()
    {
        try
        {
            var preference = Read<StartupPreference>(StartupPath);
            if (preference.Version != DesktopProfile.FormatVersion || preference.ProfileId == Guid.Empty)
                throw new InvalidDataException("The saved startup profile setting is invalid.");
            return preference.ProfileId;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    internal void SetStartup(Guid? id)
    {
        using var mutation = LockMutation();
        if (id is Guid profile)
            Load(profile);
        WriteStartup(id);
    }

    internal void Delete(Guid id)
    {
        string path = ProfilePath(id);
        using var mutation = LockMutation();
        Guid? startupProfile;
        try
        {
            startupProfile = ReadStartup();
        }
        catch (InvalidDataException)
        {
            startupProfile = null;
        }
        if (startupProfile == id)
            WriteStartup(null);
        File.Delete(path);
    }

    private void WriteStartup(Guid? id) =>
        Write(StartupPath, new StartupPreference(DesktopProfile.FormatVersion, id));

    private FileStream LockMutation()
    {
        Directory.CreateDirectory(directory);
        try
        {
            return new FileStream(Path.Combine(directory, ".profiles.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException error) when ((error.HResult & 0xFFFF) is 32 or 33)
        {
            throw new InvalidOperationException("Another RGfanboy window is saving profiles. Try again shortly.", error);
        }
    }

    private string ProfilePath(Guid id)
    {
        if (id == Guid.Empty)
            throw new InvalidDataException("The profile identifier is invalid.");
        return Path.Combine(ProfilesPath, $"{id:N}.json");
    }

    private static DesktopProfile Validate(DesktopProfile profile)
    {
        if (profile.Version != DesktopProfile.FormatVersion || profile.Id == Guid.Empty)
            throw new InvalidDataException("The profile version or identifier is invalid.");
        string? name = profile.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 60 || name.Any(char.IsControl))
            throw new InvalidDataException("Enter a profile name between 1 and 60 characters.");
        if (profile.Curve is null)
            throw new InvalidDataException("The profile has no fan curve.");
        FanCurve.Create(profile.Curve);
        if (profile.Header is null || profile.Colour is null ||
            RgbCommandOptions.Parse(["rgb", "set", profile.Header, profile.Colour]) is not { Zone: { } header } rgb)
        {
            throw new InvalidDataException("The profile must include a supported lighting header and six-digit hex colour.");
        }
        if (!Enum.IsDefined(profile.DisplaySource) || !Enum.IsDefined(profile.Routine))
            throw new InvalidDataException("The profile contains an unknown display source or routine.");

        return profile with
        {
            Name = name,
            Header = header,
            Colour = rgb.ColourText,
            DisplaySource = profile.DisplaySource == ProfileDisplaySource.Hwinfo ? ProfileDisplaySource.PawnIo : profile.DisplaySource
        };
    }

    private static T Read<T>(string path) where T : class
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (file.Length > 64 * 1024)
                throw new InvalidDataException("The profile file exceeds 64 KiB.");
            return JsonSerializer.Deserialize<T>(file, JsonOptions) ??
                throw new InvalidDataException("The file contains no data.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("The file does not match the expected profile format.", error);
        }
    }

    private static void Write<T>(string path, T value)
    {
        string folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        string staging = Path.Combine(folder, $"{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(staging, JsonSerializer.Serialize(value, JsonOptions));
            File.Move(staging, path, overwrite: true);
        }
        finally
        {
            File.Delete(staging);
        }
    }

    private sealed record StartupPreference(int Version, Guid? ProfileId);
}
