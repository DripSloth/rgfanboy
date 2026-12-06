using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace RGfanboy_Desktop;

public partial class App : Application
{
    private MainWindow? window;
    private AppInstance? instance;

    public App()
    {
        InitializeComponent();
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        instance = AppInstance.FindOrRegisterForKey("RGfanboy");
        if (!instance.IsCurrent)
        {
            try
            {
                await instance.RedirectActivationToAsync(AppInstance.GetCurrent().GetActivatedEventArgs());
            }
            finally
            {
                Exit();
            }
            return;
        }

        window = new MainWindow();
        instance.Activated += (_, _) => window.DispatcherQueue.TryEnqueue(window.ShowWindow);
        window.Activate();
        if (Environment.GetCommandLineArgs().Contains("--start-in-tray"))
            window.DispatcherQueue.TryEnqueue(window.HideToTray);
    }
}
