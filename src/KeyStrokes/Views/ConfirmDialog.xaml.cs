using System.Windows;

namespace KeyStrokes.Views;

/// <summary>A yes/no question in the app's own style. Cancel is the default.</summary>
public partial class ConfirmDialog : Window
{
    private ConfirmDialog()
    {
        InitializeComponent();
        Loaded += (_, __) => CancelButton.Focus();
    }

    public static bool Ask(Window? owner, string heading, string message, string confirmLabel)
    {
        var dialog = new ConfirmDialog();
        dialog.Heading.Text = heading;
        dialog.Message.Text = message;
        dialog.ConfirmButton.Content = confirmLabel;
        if (owner is { IsVisible: true }) dialog.Owner = owner;
        else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return dialog.ShowDialog() == true;
    }

    private void OnConfirm(object sender, RoutedEventArgs e) => DialogResult = true;
}
