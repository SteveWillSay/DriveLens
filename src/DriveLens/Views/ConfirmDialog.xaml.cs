using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using DriveLens.Infrastructure;

namespace DriveLens.Views;

/// <summary>A small in-theme question box: what will happen, to which items, and one clear action.</summary>
public partial class ConfirmDialog : Window
{
    private const int MaxListedPaths = 6;

    private ConfirmDialog()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            ThemeManager.ApplyFrame(this);
            // Ask Windows 11 for rounded corners; a borderless window gets square ones otherwise.
            int round = 2;
            DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 33, ref round, sizeof(int));
        };
    }

    /// <summary>
    /// Asks before doing something to the listed paths. Returns true only if the user chose the action.
    /// </summary>
    /// <param name="caution">An extra warning; when present, Cancel becomes the default button.</param>
    /// <param name="irreversible">Styles the action as dangerous and makes Cancel the default.</param>
    public static bool Ask(Window? owner, string heading, IReadOnlyList<string> paths, string summary,
        string? caution, string actionLabel, bool irreversible)
    {
        var dialog = new ConfirmDialog { Owner = owner, ShowActivated = owner == null || owner.IsActive };
        dialog.Heading.Text = heading;
        dialog.PathList.ItemsSource = paths.Take(MaxListedPaths).ToList();
        if (paths.Count > MaxListedPaths)
        {
            dialog.MoreText.Text = $"and {paths.Count - MaxListedPaths:N0} more";
            dialog.MoreText.Visibility = Visibility.Visible;
        }
        dialog.Summary.Text = summary;
        dialog.Summary.Visibility = summary.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!string.IsNullOrEmpty(caution))
        {
            dialog.CautionText.Text = caution;
            dialog.CautionBox.Visibility = Visibility.Visible;
        }

        dialog.ConfirmButton.Content = actionLabel;
        if (irreversible) dialog.ConfirmButton.Style = (Style)dialog.FindResource("DangerButton");

        // When there is something to think twice about, pressing Enter must not be enough to go ahead.
        if (irreversible || !string.IsNullOrEmpty(caution))
        {
            dialog.CancelButton.IsDefault = true;
            dialog.Loaded += (_, _) => dialog.CancelButton.Focus();
        }
        else
        {
            dialog.ConfirmButton.IsDefault = true;
            dialog.Loaded += (_, _) => dialog.ConfirmButton.Focus();
        }
        return dialog.ShowDialog() == true;
    }

    /// <summary>Explains why something can't be done. One button, nothing to decide.</summary>
    public static void Tell(Window? owner, string heading, string message)
    {
        var dialog = new ConfirmDialog { Owner = owner, ShowActivated = owner == null || owner.IsActive };
        dialog.Heading.Text = heading;
        dialog.PathList.Visibility = Visibility.Collapsed;
        dialog.Summary.Text = message;
        dialog.Summary.Margin = new Thickness(0, 12, 0, 0);
        dialog.CancelButton.Visibility = Visibility.Collapsed;
        dialog.ConfirmButton.Content = "OK";
        dialog.ConfirmButton.IsDefault = true;
        dialog.ConfirmButton.IsCancel = true;
        dialog.Loaded += (_, _) => dialog.ConfirmButton.Focus();
        dialog.ShowDialog();
    }

    private void OnConfirm(object sender, RoutedEventArgs e) => DialogResult = true;

    private void OnDragArea(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not System.Windows.Controls.Primitives.ButtonBase)
        {
            try
            {
                DragMove();
            }
            catch (InvalidOperationException)
            {
                // The button was released before the drag began.
            }
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}
