using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ProbeCast.Web;

namespace ProbeCast;

/// <summary>Changes take effect as they are made, so there is nothing to apply.</summary>
public partial class WifiSettingsWindow : Window
{
    private readonly MainWindowViewModel? _owner;
    // Waits for a pause in typing so a half-typed port is never opened.
    private readonly DispatcherTimer _portPause = new() { Interval = TimeSpan.FromMilliseconds(900) };
    private bool _applying;
    private bool _requestingFirewall;
    private int _firewallCheck;

    public WifiSettingsWindow() => InitializeComponent();

    internal WifiSettingsWindow(MainWindowViewModel owner) : this()
    {
        _owner = owner;
        EnabledBox.IsChecked = owner.WifiEnabled;
        PortBox.Value = owner.WifiPort;
        ShowCastStatus();

        EnabledBox.IsCheckedChanged += (_, _) => ApplyChanges();
        PortBox.ValueChanged += (_, _) =>
        {
            _portPause.Stop();
            _portPause.Start();
        };
        _portPause.Tick += (_, _) => ApplyChanges();
        Opened += (_, _) => CheckFirewall();
        Closing += (_, args) =>
        {
            args.Cancel = _requestingFirewall;
            if (!args.Cancel)
                ApplyChanges();
        };
    }

    private int? EnteredPort => PortBox.Value is { } value && value == decimal.Truncate(value) && value is >= 1 and <= 65535
        ? (int)value
        : null;

    private async void ApplyChanges()
    {
        _portPause.Stop();
        if (_owner is not { } owner || _applying)
            return;

        _applying = true;
        try
        {
            // Settings can change again while the server restarts, so repeat until they match.
            while (true)
            {
                bool enabled = EnabledBox.IsChecked == true;
                if (EnteredPort is null && enabled)
                {
                    CastStatus.Text = "Enter a port from 1 to 65535.";
                    return;
                }

                int port = EnteredPort ?? owner.WifiPort;
                if (enabled == owner.WifiEnabled && port == owner.WifiPort)
                    break;

                CastStatus.Text = enabled ? "Starting…" : "Stopping…";
                await owner.ApplyWifiSettingsAsync(enabled, port);
            }

            ShowCastStatus();
            CheckFirewall();
        }
        catch (Exception exception)
        {
            CastStatus.Text = exception.Message;
        }
        finally
        {
            _applying = false;
        }
    }

    private void ShowCastStatus()
    {
        if (_owner is { } owner)
            CastStatus.Text = !owner.WifiEnabled ? "Turn this on to see your probes on a phone or another computer."
                : owner.HasDashboard ? $"Sharing at {owner.DashboardUrl}" : owner.DashboardStatus;
    }

    private async void CheckFirewall()
    {
        if (_owner is null || _requestingFirewall)
            return;

        int check = ++_firewallCheck;
        int port = _owner.WifiPort;
        var firewall = await Task.Run(() => WindowsFirewall.Check(port));
        if (check != _firewallCheck)
            return;

        FirewallStatus.Text = firewall.Message;
        AllowButton.IsVisible = firewall.NeedsRule;
    }

    private async void AllowFirewall(object? sender, RoutedEventArgs args)
    {
        if (_owner is null || _requestingFirewall)
            return;

        _requestingFirewall = true;
        _firewallCheck++;
        AllowButton.IsEnabled = PortBox.IsEnabled = EnabledBox.IsEnabled = false;
        string? problem = null;
        try
        {
            FirewallStatus.Text = "Waiting for Windows administrator approval…";
            if (!await WindowsFirewall.RequestAllowanceAsync(EnteredPort ?? _owner.WifiPort))
                problem = "Administrator approval was canceled.";
        }
        catch (Exception exception)
        {
            problem = exception.Message;
        }
        finally
        {
            _requestingFirewall = false;
            AllowButton.IsEnabled = PortBox.IsEnabled = EnabledBox.IsEnabled = true;
        }

        if (problem is null)
            CheckFirewall();
        else
            FirewallStatus.Text = problem;
    }

    private void CloseSettings(object? sender, RoutedEventArgs args) => Close();
}
