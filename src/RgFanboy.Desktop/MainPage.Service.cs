using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace RGfanboy_Desktop;

public sealed partial class MainPage
{
    private IDisposable? serviceLease;
    private CancellationTokenSource? serviceStartup;
    private bool serviceUpdating;
    private bool hardwareInitialised;
    private bool HardwareReady => hardwareInitialised && !closeWhenFinished;

    private async Task StartHardware()
    {
        using var startup = new CancellationTokenSource();
        serviceStartup = startup;
        try
        {
            if (WindowsOutputService.IsInstalled)
            {
                OperationText.Text = "Waiting for the Windows service to release the hardware…";
                (serviceLease, var outputs) = await Task.Run(() =>
                {
                    var lease = WindowsOutputService.TakeDesktopControl(startup.Token);
                    try
                    {
                        return (lease, WindowsOutputService.Load());
                    }
                    catch
                    {
                        lease.Dispose();
                        throw;
                    }
                });
                preferences = WindowsOutputService.WithOutputs(preferences, outputs);
                if (DisplayView is not null && preferences.Display is { } display)
                    LoadRememberedDisplay(display);
                OperationText.Text = "Desktop has control · Windows service on standby";
            }
            hardwareInitialised = true;
        }
        catch (OperationCanceledException) when (startup.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            OperationText.Text = "Hardware control unavailable";
            ShowError("Could not take control of the hardware", error.Message);
        }
        finally
        {
            serviceStartup = null;
        }
        if (!HardwareReady)
        {
            FinishClose();
            return;
        }

        UpdateControls();
        _ = ReadMonitor(live: true);
        var profile = TryStartProfile();
        if (!lightingChecked)
            _ = ReadRgb();
        await profile;
    }

    private async void WindowsServiceClicked(object sender, RoutedEventArgs args)
    {
        if (serviceUpdating || serviceStartup is not null || closeWhenFinished)
            return;
        if (!elevated)
        {
            ShowError("Administrator access required", "Open RGfanboy.exe as administrator to manage the Windows service.");
            return;
        }

        serviceUpdating = true;
        try
        {
            string status = await Task.Run(WindowsOutputService.Status);
            bool installed = status != "Disabled";
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Windows service",
                Content = new TextBlock
                {
                    Text = $"Status · {status}\n\n" +
                        "Starts at boot and restores the last applied lighting, AIO display and cooling settings without a Windows sign-in. " +
                        "The desktop takes control while it is open. Closing it returns control to the service.",
                    TextWrapping = TextWrapping.Wrap
                },
                PrimaryButtonText = status switch { "Disabled" => "Install and start", "Stopped" => "Start", _ => "" },
                SecondaryButtonText = installed ? "Remove" : "",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close
            };
            var choice = await dialog.ShowAsync();
            if (choice == ContentDialogResult.None || closeWhenFinished)
                return;

            if (choice == ContentDialogResult.Secondary)
            {
                if (serviceLease is not null)
                    preferenceStore.Save(current => WindowsOutputService.WithOutputs(current, preferences));
                await Task.Run(() => WindowsOutputService.Remove(serviceLease is not null));
                serviceLease?.Dispose();
                serviceLease = null;
                OperationText.Text = "Windows service removed";
                if (!hardwareInitialised && !closeWhenFinished)
                    await StartHardware();
            }
            else if (installed)
            {
                await Task.Run(WindowsOutputService.Start);
                OperationText.Text = "Windows service running";
            }
            else
            {
                var snapshot = preferences;
                serviceLease = await Task.Run(() => WindowsOutputService.Install(snapshot));
                WindowsOutputService.Save(preferences);
                OperationText.Text = "Windows service installed · starts before sign-in";
            }
        }
        catch (Exception error)
        {
            ShowError("Could not update the Windows service", error.Message);
        }
        finally
        {
            serviceUpdating = false;
            UpdateControls();
            FinishClose();
        }
    }
}
