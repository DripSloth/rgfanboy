using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RGfanboy.Discovery;

namespace RGfanboy_Desktop;

public sealed partial class MainPage
{
    private bool signInUpdating;

    private async void SignInStartupClicked(object sender, RoutedEventArgs args)
    {
        if (signInUpdating || closeWhenFinished)
            return;
        if (!elevated)
        {
            ShowError("Administrator access required", "Launch RGfanboy.exe to set up Windows sign-in startup.");
            return;
        }
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Start at Windows sign-in",
            Content = "Start RGfanboy in the notification area when you sign in to restore the last applied hardware settings.",
            PrimaryButtonText = "Enable",
            SecondaryButtonText = "Disable",
            CloseButtonText = "Cancel"
        };
        var choice = await dialog.ShowAsync();
        if (choice is ContentDialogResult.None)
            return;
        signInUpdating = true;
        try
        {
            bool enable = choice == ContentDialogResult.Primary;
            await Task.Run(() => WindowsSignIn.SetEnabled(enable));
            OperationText.Text = enable ? "RGfanboy will start at Windows sign-in" : "Windows sign-in startup disabled";
        }
        catch (Exception error)
        {
            ShowError("Could not update Windows sign-in startup", error.Message);
        }
        finally
        {
            signInUpdating = false;
            FinishClose();
        }
    }

    private void RestoreHardware(ProfileRoutine? startupRoutine)
    {
        if (startupRoutine != ProfileRoutine.Lighting && preferences.AppliedLighting.Count != 0)
        {
            EnsureView("lighting");
            QueueLighting(preferences.AppliedLighting.Select(pair => (pair.Key, pair.Value)).ToArray());
        }
        if (startupRoutine != ProfileRoutine.Display && preferences is { ResumeDisplay: true, Display: { } display })
        {
            EnsureView("display");
            LoadRememberedDisplay(display);
            if (CanStartDesktopDisplay())
                _ = StartDisplay();
        }
        if (startupRoutine != ProfileRoutine.FanCurve && HasMotherboardAccess && preferences.Cooling is { } saved)
        {
            try
            {
                EnsureView("cooling");
                var preset = CoolingPreset.All.FirstOrDefault(mode => mode.Name == saved.Preset);
                var curve = preset?.Cpu ?? FanCurve.Create(saved.Points);
                if (preset is null)
                    LoadCurve(curve);
                else
                    CoolingMode.SelectedIndex = CoolingPreset.All.ToList().IndexOf(preset) + 1;
                _ = StartCoolingCurve(curve, preset);
            }
            catch (InvalidDataException error)
            {
                ShowError("Could not restore the fan curve", error.Message);
            }
        }
    }
}
