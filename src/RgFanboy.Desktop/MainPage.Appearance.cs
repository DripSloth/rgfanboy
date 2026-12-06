using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace RGfanboy_Desktop;

public sealed partial class MainPage
{
    private readonly DesktopPreferenceStore preferenceStore = new();
    private DesktopPreferences preferences = new();
    private bool loadingAppearance;

    internal ElementTheme PreferredTheme => (ElementTheme)preferences.Theme;
    internal event Action<ElementTheme>? ThemeChanged;

    private void LoadAppearance()
    {
        try
        {
            preferences = preferenceStore.Read();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowError("Could not load RGfanboy settings", error.Message);
        }
        SetAppearancePicker();
    }

    private void SetAppearancePicker()
    {
        loadingAppearance = true;
        AppearancePicker.SelectedIndex = preferences.Theme;
        loadingAppearance = false;
    }

    private bool SavePreferences(Func<DesktopPreferences, DesktopPreferences> change, bool clearError = true)
    {
        try
        {
            var previousTheme = PreferredTheme;
            preferences = preferenceStore.Save(current => change(serviceLease is null ? current :
                WindowsOutputService.WithOutputs(current, preferences)));
            if (previousTheme != PreferredTheme)
                ThemeChanged?.Invoke(PreferredTheme);
            SetAppearancePicker();
            if (serviceLease is not null && !serviceUpdating)
                WindowsOutputService.Save(preferences);
            if (clearError)
                ErrorBar.IsOpen = false;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowError("Could not save RGfanboy settings", error.Message);
            return false;
        }
    }

    private void AppearanceChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!loadingAppearance && AppearancePicker?.SelectedIndex is >= 0 and <= 2 &&
            !SavePreferences(current => current with { Theme = AppearancePicker.SelectedIndex }))
            SetAppearancePicker();
    }

    private static void ArrangeColumns(Grid layout, FrameworkElement second, double width, double breakpoint)
    {
        bool wide = width >= breakpoint;
        if (wide == (layout.ColumnDefinitions.Count == 2))
            return;
        if (wide)
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        else
            layout.ColumnDefinitions.RemoveAt(1);
        Grid.SetColumn(second, wide ? 1 : 0);
        Grid.SetRow(second, wide ? 0 : 1);
    }
}
