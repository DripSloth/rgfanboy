using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RGfanboy.Discovery;

namespace RGfanboy_Desktop;

public sealed partial class MainPage
{
    private readonly DesktopProfileStore profileStore = new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RGfanboy"));
    private Guid? startupProfileId;
    private Guid? loadedProfileId;
    private bool startupSettingUnreadable;
    private bool wideProfileLayout;

    private DesktopProfile? SelectedProfile => SavedProfiles?.SelectedItem as DesktopProfile;

    private void RefreshProfiles(Guid? selectId = null)
    {
        try
        {
            selectId ??= SelectedProfile?.Id ?? loadedProfileId;
            var catalogue = profileStore.ReadCatalogue();
            SavedProfiles.ItemsSource = catalogue.Profiles;
            SavedProfiles.SelectedItem = catalogue.Profiles.FirstOrDefault(profile => profile.Id == selectId)
                ?? catalogue.Profiles.FirstOrDefault();
            ProfileLibraryText.Text = catalogue.Profiles.Count switch
            {
                0 => "No profiles saved yet.",
                1 => "1 saved profile",
                _ => $"{catalogue.Profiles.Count} saved profiles"
            };
            if (catalogue.Problems.Count > 0)
                ProfileLibraryText.Text += $" · {catalogue.Problems.Count} unreadable";

            startupSettingUnreadable = false;
            try
            {
                startupProfileId = profileStore.ReadStartup();
            }
            catch (InvalidDataException)
            {
                startupProfileId = null;
                startupSettingUnreadable = true;
            }
            var startup = catalogue.Profiles.FirstOrDefault(profile => profile.Id == startupProfileId);
            StartupProfileText.Text = startupSettingUnreadable ? "The startup setting is unreadable. Clear it or choose a profile." :
                startup is not null ? $"{startup.Name} · {RoutineName(startup.Routine)}" :
                startupProfileId is null ? "No startup profile selected." : "The selected startup profile is unavailable.";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            ShowError("Could not read profiles", error.Message);
        }
        UpdateProfileControls();
    }

    private void UpdateProfileControls()
    {
        if (ProfileActions is null || ClearStartupButton is null)
            return;
        bool idle = !closeWhenFinished;
        bool selected = SelectedProfile is not null;
        LoadProfileButton.IsEnabled = idle && selected;
        DeleteProfileButton.IsEnabled = idle && selected;
        SelectedRoutineText.Text = SelectedProfile is { } chosen ? $"Saved routine · {RoutineName(chosen.Routine)}" : "";
        StartupProfileDetail.Text = serviceLease is null ? "Runs the selected routine when RGfanboy opens."
            : "The Windows service uses its remembered output settings.";
        SaveProfileActions.IsEnabled = idle;
        StartupProfileActions.IsEnabled = idle;
        UpdateProfileButton.IsEnabled = selected;
        SetStartupButton.IsEnabled = selected && SelectedProfile?.Id != startupProfileId;
        ClearStartupButton.IsEnabled = startupProfileId is not null || startupSettingUnreadable;
        RunProfileButton.IsEnabled = SelectedProfile is { } profile && CanRunProfile(profile);
        SavedProfiles.IsEnabled = idle;
        ProfileName.IsEnabled = idle;
        ProfileRoutineInput.IsEnabled = idle;
    }

    private void ProfileLayoutResized(object sender, SizeChangedEventArgs args)
    {
        bool wide = args.NewSize.Width >= 720;
        if (wide == wideProfileLayout)
            return;
        wideProfileLayout = wide;
        ProfileLayout.ColumnDefinitions.Clear();
        ProfileLayout.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        if (wide)
            ProfileLayout.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        ProfileLayout.RowDefinitions.Clear();
        for (int index = 0; index < (wide ? 2 : 3); index++)
            ProfileLayout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Grid.SetColumn(ProfileEditorCard, wide ? 1 : 0);
        Grid.SetRow(ProfileEditorCard, wide ? 0 : 1);
        Grid.SetRow(ProfileStartupCard, wide ? 1 : 2);
        Grid.SetColumnSpan(ProfileStartupCard, wide ? 2 : 1);
    }

    private void SelectedProfileChanged(object sender, SelectionChangedEventArgs args)
    {
        if (ProfileName is not null && SelectedProfile is DesktopProfile profile)
        {
            ProfileName.Text = profile.Name;
            ProfileRoutineInput.SelectedIndex = (int)profile.Routine;
        }
        UpdateProfileControls();
    }

    private void SaveNewProfileClicked(object sender, RoutedEventArgs args) => SaveProfile(Guid.NewGuid());

    private void UpdateProfileClicked(object sender, RoutedEventArgs args)
    {
        if (SelectedProfile is DesktopProfile profile)
            SaveProfile(profile.Id);
    }

    private void SaveProfile(Guid id)
    {
        try
        {
            if (previewCurve is not FanCurve curve)
                throw new InvalidDataException("Correct the case fan curve before saving the profile.");
            if (RgbOptions() is not { Zone: { } header } lighting)
                throw new InvalidDataException("Enter a valid hex colour in Lighting before saving.");
            var solid = lighting with { Colour = LightingLevelDraft().OutputColour(lighting.Colour) };
            var profile = profileStore.Save(new(DesktopProfile.FormatVersion, id, ProfileName.Text, curve.Points.ToArray(),
                header, solid.ColourText, SelectedDisplaySource, (ProfileRoutine)ProfileRoutineInput.SelectedIndex));
            ErrorBar.IsOpen = false;
            OperationText.Text = $"Saved {profile.Name}";
            RefreshProfiles(id);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            ShowError("Could not save the profile", error.Message);
        }
    }

    private void LoadProfileClicked(object sender, RoutedEventArgs args)
    {
        if (SelectedProfile is DesktopProfile profile)
            LoadProfileSettings(profile);
    }

    private void LoadProfileSettings(DesktopProfile profile)
    {
        LoadCurve(FanCurve.Create(profile.Curve));
        lightingHeader = profile.Header;
        lightingColour = profile.Colour;
        if (LightingView is not null)
            ApplyLightingSettings();
        displayPreference = profile.DisplaySource;
        if (DisplayView is not null)
            LoadDisplayPreference();
        if (ProfilesView is not null)
        {
            ProfileName.Text = profile.Name;
            ProfileRoutineInput.SelectedIndex = (int)profile.Routine;
        }
        loadedProfileId = profile.Id;
        ErrorBar.IsOpen = false;
        OperationText.Text = $"Loaded settings from {profile.Name}";
    }

    private async void RunProfileClicked(object sender, RoutedEventArgs args)
    {
        if (SelectedProfile is DesktopProfile profile)
            await RunProfile(profile);
    }

    private async Task TryStartProfile()
    {
        bool loadOnly = Environment.GetCommandLineArgs().Contains("--load-startup-only");
        DesktopProfile? profile = null;
        try
        {
            if (profileStore.ReadStartup() is Guid profileId)
                profile = profileStore.Load(profileId);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            ShowError("Could not load the startup profile", error.Message);
        }
        if (profile is not null && (loadOnly || profile.Routine == ProfileRoutine.LoadOnly))
            LoadProfileSettings(profile);
        if (loadOnly)
            return;
        if (serviceLease is not null)
        {
            RestoreHardware(null);
            return;
        }

        var startup = profile is { Routine: not ProfileRoutine.LoadOnly } ? RunProfile(profile) : Task.CompletedTask;
        RestoreHardware(profile?.Routine);
        await startup;
    }

    private async Task RunProfile(DesktopProfile profile)
    {
        if (closeWhenFinished)
            return;
        if (!CanRunProfile(profile))
        {
            ShowError("Profile routine unavailable", "Check the hardware view for administrator requirements or stop the active operation.");
            return;
        }
        LoadProfileSettings(profile);
        switch (profile.Routine)
        {
            case ProfileRoutine.Monitor:
                Navigation.SelectedItem = MonitorNav;
                _ = ReadMonitor(live: true);
                break;
            case ProfileRoutine.Lighting:
                SelectPage("lighting");
                ApplyProfileColour();
                break;
            case ProfileRoutine.FanCurve:
                SelectPage("cooling");
                await StartCurve();
                break;
            case ProfileRoutine.Display:
                SelectPage("display");
                await StartDisplay();
                break;
        }
    }

    private bool CanRunProfile(DesktopProfile profile) => profile.Routine switch
    {
        ProfileRoutine.Monitor => HardwareReady,
        ProfileRoutine.Lighting => HardwareReady,
        ProfileRoutine.FanCurve => HasMotherboardAccess && CanStart(HardwareArea.Cooling),
        ProfileRoutine.Display => CanStartDisplay(profile.DisplaySource),
        _ => false
    };

    private void SelectPage(string tag)
    {
        EnsureView(tag);
        Navigation.SelectedItem = Navigation.MenuItems.OfType<NavigationViewItem>().First(item => item.Tag as string == tag);
    }

    private void SetStartupClicked(object sender, RoutedEventArgs args)
    {
        if (SelectedProfile is DesktopProfile profile)
            SaveStartup(profile.Id);
    }

    private void ClearStartupClicked(object sender, RoutedEventArgs args) => SaveStartup(null);

    private void SaveStartup(Guid? id)
    {
        try
        {
            profileStore.SetStartup(id);
            ErrorBar.IsOpen = false;
            OperationText.Text = id is null ? "Startup profile cleared" : "Startup profile saved";
            RefreshProfiles();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            ShowError("Could not save the startup setting", error.Message);
        }
    }

    private async void DeleteProfileClicked(object sender, RoutedEventArgs args)
    {
        if (SelectedProfile is not DesktopProfile profile)
            return;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = $"Delete {profile.Name}?",
                Content = "This removes the saved profile and its startup selection.",
                PrimaryButtonText = "Delete",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return;
            profileStore.Delete(profile.Id);
            if (loadedProfileId == profile.Id)
                loadedProfileId = null;
            ProfileName.Text = "";
            ErrorBar.IsOpen = false;
            OperationText.Text = $"Deleted {profile.Name}";
            RefreshProfiles();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            ShowError("Could not delete the profile", error.Message);
        }
    }

    private static string RoutineName(ProfileRoutine routine) => routine switch
    {
        ProfileRoutine.Monitor => "live monitoring",
        ProfileRoutine.Lighting => "apply the saved colour",
        ProfileRoutine.FanCurve => "run the case fan curve",
        ProfileRoutine.Display => "start AIO display telemetry",
        _ => "load settings only"
    };
}
