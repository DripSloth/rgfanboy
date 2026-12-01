using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace RgFanboy_Desktop;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppTitleBar.Subtitle = Shell.IsElevated ? "Administrator" : "v0.6 preview";
        AppWindow.Resize(new SizeInt32(1280, 936));
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        Shell.SetOwner(AppWindow.Id);
        Shell.ReadyToClose += Close;
        AppWindow.Closing += (_, args) => args.Cancel = !Shell.RequestClose();
        Closed += (_, _) => Shell.ReleaseGpu();
    }
}
