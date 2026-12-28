using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ProbeCast;

public partial class ProbeDiscoveryWindow : Window
{
    public ProbeDiscoveryWindow() => InitializeComponent();

    private void Dismiss(object? sender, RoutedEventArgs args) => Close();
}
