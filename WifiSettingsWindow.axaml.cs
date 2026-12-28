using Avalonia.Controls;
using Avalonia.Interactivity;
using ProbeCast.Web;

namespace ProbeCast;

public partial class WifiSettingsWindow : Window
{
    private MainWindowViewModel? _owner;
    private bool _busy;

    public WifiSettingsWindow()
    {
        InitializeComponent();
        PortBox.ValueChanged += (_, _) => FirewallStatus.Text = "Check the firewall for this port.";
        Closing += (_, args) => args.Cancel = _busy;
    }

    internal WifiSettingsWindow(MainWindowViewModel owner) : this()
    {
        _owner = owner;
        EnabledBox.IsChecked = owner.WifiEnabled;
        PortBox.Value = owner.WifiPort;
        CastStatus.Text = owner.HasDashboard ? owner.DashboardUrl : owner.DashboardStatus;
        Opened += (_, _) => CheckFirewall(this, new RoutedEventArgs());
    }

    private void CheckFirewall(object? sender, RoutedEventArgs args) =>
        Run(async () =>
        {
            int port = GetPort();
            FirewallStatus.Text = await Task.Run(() => WindowsFirewall.Check(port));
        }, FirewallStatus);

    private void AllowFirewall(object? sender, RoutedEventArgs args) =>
        Run(async () =>
        {
            int port = GetPort();
            FirewallStatus.Text = "Waiting for Windows administrator approval…";
            if (await WindowsFirewall.RequestAllowanceAsync(port))
                FirewallStatus.Text = await Task.Run(() => WindowsFirewall.Check(port));
            else
                FirewallStatus.Text = "Administrator approval was canceled.";
        }, FirewallStatus);

    private void ApplySettings(object? sender, RoutedEventArgs args) =>
        Run(async () =>
        {
            if (_owner is null)
                return;

            await _owner.ApplyWifiSettingsAsync(EnabledBox.IsChecked == true, GetPort());
            CastStatus.Text = _owner.HasDashboard ? _owner.DashboardUrl : _owner.DashboardStatus;
        }, CastStatus);

    private int GetPort()
    {
        if (PortBox.Value is not { } value || value != decimal.Truncate(value) || value is < 1 or > 65535)
            throw new InvalidOperationException("Enter a whole-number port between 1 and 65535.");

        return (int)value;
    }

    private async void Run(Func<Task> action, TextBlock feedback)
    {
        if (_busy)
            return;

        _busy = true;
        EnabledBox.IsEnabled = PortBox.IsEnabled = false;
        try
        {
            await action();
        }
        catch (Exception exception)
        {
            feedback.Text = exception.Message;
        }
        finally
        {
            _busy = false;
            EnabledBox.IsEnabled = PortBox.IsEnabled = true;
        }
    }

    private void CloseSettings(object? sender, RoutedEventArgs args) => Close();
}
