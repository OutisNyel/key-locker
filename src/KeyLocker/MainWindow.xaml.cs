using System.Windows;
using System.Windows.Media;

namespace KeyLocker;

public partial class MainWindow : Window
{
    private static readonly Brush StatusBrush =
        new SolidColorBrush(Color.FromRgb(57, 116, 71));

    private static readonly Brush ErrorBrush =
        new SolidColorBrush(Color.FromRgb(183, 28, 28));

    internal event EventHandler? SaveRequested;

    internal event EventHandler? LockRequested;

    public MainWindow()
    {
        InitializeComponent();
    }

    internal string UnlockString
    {
        get
        {
            if (Dispatcher.CheckAccess())
            {
                return UnlockStringTextBox.Text;
            }

            return Dispatcher.Invoke(() => UnlockStringTextBox.Text);
        }
        set => RunOnUiThread(() => UnlockStringTextBox.Text = value ?? string.Empty);
    }

    internal string ConfigurationPath
    {
        get
        {
            if (Dispatcher.CheckAccess())
            {
                return ConfigurationPathTextBox.Text;
            }

            return Dispatcher.Invoke(() => ConfigurationPathTextBox.Text);
        }
        set => RunOnUiThread(() => ConfigurationPathTextBox.Text = value ?? string.Empty);
    }

    internal void SetBusy(bool isBusy)
    {
        RunOnUiThread(() =>
        {
            UnlockStringTextBox.IsEnabled = !isBusy;
            SaveButton.IsEnabled = !isBusy;
            LockButton.IsEnabled = !isBusy;
            BusyProgressBar.Visibility = isBusy ? Visibility.Visible : Visibility.Collapsed;
        });
    }

    internal void SetStatus(string? message, bool isError = false)
    {
        RunOnUiThread(() =>
        {
            StatusTextBlock.Text = message ?? string.Empty;
            StatusTextBlock.Foreground = isError ? ErrorBrush : StatusBrush;
        });
    }

    internal void SetError(string message)
    {
        SetStatus(message, isError: true);
    }

    internal void SetNormalModeVisible(bool visible)
    {
        RunOnUiThread(() =>
        {
            if (!visible)
            {
                Hide();
                return;
            }

            if (!IsVisible)
            {
                Show();
            }

            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }

            Activate();
            UnlockStringTextBox.Focus();
        });
    }

    private void SaveButton_OnClick(object sender, RoutedEventArgs e)
    {
        SaveRequested?.Invoke(this, EventArgs.Empty);
    }

    private void LockButton_OnClick(object sender, RoutedEventArgs e)
    {
        LockRequested?.Invoke(this, EventArgs.Empty);
    }

    private void RunOnUiThread(Action action)
    {
        if (Dispatcher.CheckAccess())
        {
            action();
            return;
        }

        Dispatcher.Invoke(action);
    }
}
