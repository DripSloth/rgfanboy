using RgFanboy.Discovery;

internal static class ProfileTests
{
    internal static void Run()
    {
        string root = Directory.CreateTempSubdirectory("rgfanboy-profile-tests-").FullName;
        var store = new DesktopProfileStore(root);
        var profile = new DesktopProfile(1, Guid.NewGuid(), " Quiet ",
            [new(35, 45), new(70, 100)], "jaf", "306090", ProfileDisplaySource.Hwinfo, ProfileRoutine.Monitor);
        string folder = Path.Combine(root, "Profiles");
        try
        {
            Check(store.ReadCatalogue().Profiles.Count == 0 && store.ReadStartup() is null, "read-only first launch");
            var saved = store.Save(profile);
            Check(saved.Name == "Quiet" && saved.Header == "JAF" && saved.Colour == "#306090", "normalised settings");
            var loaded = store.Load(profile.Id);
            Check(loaded.Id == saved.Id && loaded.Curve.SequenceEqual(saved.Curve) &&
                loaded.DisplaySource == ProfileDisplaySource.PawnIo && loaded.Routine == ProfileRoutine.Monitor, "round trip");
            string savedPath = Path.Combine(folder, $"{profile.Id:N}.json");
            File.WriteAllText(savedPath, File.ReadAllText(savedPath).Replace("\"PawnIo\"", "\"Hwinfo\"", StringComparison.Ordinal));
            Check(store.Load(profile.Id).DisplaySource == ProfileDisplaySource.PawnIo, "load legacy HWiNFO display profile as native CPU");
            Check(File.ReadAllText(savedPath).Contains("\"Hwinfo\"", StringComparison.Ordinal), "leave legacy file intact until saved");
            Reject<InvalidOperationException>(() => store.Save(profile with { Id = Guid.NewGuid(), Name = "quiet" }));
            Reject<InvalidDataException>(() => store.Save(profile with { Colour = "wrong" }));
            Reject<InvalidDataException>(() => store.Save(profile with { Curve = [new(50, 80), new(40, 90)] }));
            Reject<InvalidDataException>(() => store.Save(profile with { Routine = (ProfileRoutine)10 }));
            Check(store.Load(profile.Id).Name == "Quiet", "preserve existing settings after validation failure");
            Check(store.Save(profile with { Name = "Desktop", Routine = ProfileRoutine.LoadOnly }).Name == "Desktop", "update by identifier");
            store.SetStartup(profile.Id);
            Check(store.ReadStartup() == profile.Id, "start-up preference round trip");
            Reject<FileNotFoundException>(() => store.SetStartup(Guid.NewGuid()));
            Check(store.ReadStartup() == profile.Id, "preserve existing start-up selection after a failed update");
            using (var otherWindow = new FileStream(Path.Combine(root, ".profiles.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Reject<InvalidOperationException>(() => store.SetStartup(null));
            Check(store.ReadStartup() == profile.Id, "preserve the startup selection while another window is saving");
            string damaged = Path.Combine(folder, $"{Guid.NewGuid():N}.json");
            File.WriteAllText(damaged, "{broken");
            var catalogue = store.ReadCatalogue();
            Check(catalogue.Profiles.Count == 1 && catalogue.Problems.Count == 1, "report corruption without hiding valid profiles");
            store.Delete(profile.Id);
            Check(store.ReadStartup() is null && store.ReadCatalogue().Profiles.Count == 0, "remove the start-up link with the profile");
            Console.WriteLine("18 profile checks passed.");
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                foreach (string file in Directory.GetFiles(folder))
                    File.Delete(file);
                Directory.Delete(folder);
            }
            foreach (string file in Directory.GetFiles(root))
                File.Delete(file);
            Directory.Delete(root);
        }
    }

    private static void Check(bool condition, string description)
    {
        if (!condition)
            throw new InvalidOperationException($"Profile check failed: {description}.");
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
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}
