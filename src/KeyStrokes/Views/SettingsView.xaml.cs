using System.Windows.Controls;
using System.Windows.Input;
using KeyStrokes.ViewModels;

namespace KeyStrokes.Views;

public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();

    private void OnRunningAppsOpened(object? sender, EventArgs e)
        => (DataContext as SettingsViewModel)?.LoadRunningApps();

    // A closed ComboBox changes selection on arrows and the wheel; open the list instead.
    private void OnRunningAppsKeyDown(object sender, KeyEventArgs e)
    {
        if (RunningAppPicker.IsDropDownOpen) return;
        if (e.Key is Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End)
        {
            RunningAppPicker.IsDropDownOpen = true;
            e.Handled = true;
        }
    }

    private void OnRunningAppsWheel(object sender, MouseWheelEventArgs e)
    {
        if (!RunningAppPicker.IsDropDownOpen) e.Handled = true;
    }

    // Picked on close rather than on selection change, so arrowing through the list
    // with the keyboard does not add every app on the way.
    private void OnRunningAppsClosed(object? sender, EventArgs e)
    {
        if (RunningAppPicker.SelectedItem is not string name) return;
        (DataContext as SettingsViewModel)?.AddProtectedApp(name);
        RunningAppPicker.SelectedIndex = -1;
    }
}
