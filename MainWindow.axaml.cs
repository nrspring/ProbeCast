using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;

namespace ProbeCast;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel = new();
    private bool _closeApproved;
    private bool _finishing;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;
        Opened += async (_, _) => await _viewModel.InitializeAsync();
        Closing += OnClosing;
        Closed += (_, _) => _viewModel.Dispose();
    }

    private async void CopyDashboardLink(object? sender, RoutedEventArgs args)
    {
        if (Clipboard is { } clipboard && _viewModel.HasDashboard)
            await clipboard.SetTextAsync(_viewModel.DashboardUrl);
    }

    private async void ChooseDatabaseFolder(object? sender, RoutedEventArgs args)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose where to store ProbeCast.sqlite"
        });

        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } folder)
            await _viewModel.OpenDatabaseAsync(Path.Combine(folder, "ProbeCast.sqlite"), create: true);
    }

    private async void ChooseExistingDatabase(object? sender, RoutedEventArgs args)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open an existing cook database",
            FileTypeFilter = [new FilePickerFileType("SQLite database") { Patterns = ["*.sqlite", "*.sqlite3", "*.db"] }]
        });

        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
            await _viewModel.OpenDatabaseAsync(path, create: false);
    }

    private async void OpenWifiSettings(object? sender, RoutedEventArgs args) =>
        await new WifiSettingsWindow(_viewModel).ShowDialog(this);

    private async void SetTargets(object? sender, RoutedEventArgs args) =>
        await new TargetsWindow(_viewModel).ShowDialog(this);

    private async void DiscoverProbes(object? sender, RoutedEventArgs args)
    {
        _viewModel.RetryBluetoothCommand.Execute(null);
        await new ProbeDiscoveryWindow { DataContext = _viewModel }.ShowDialog(this);
    }

    private async void DeleteSelectedCook(object? sender, RoutedEventArgs args)
    {
        if (!_viewModel.CanDeleteCook || _viewModel.SelectedCook is not { } cook)
            return;

        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var delete = new Button { Content = "Delete cook", Classes = { "danger" } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8, Children = { cancel, delete } };
        var message = new TextBlock
        {
            Text = $"Delete “{cook.Title}” and all its saved readings?",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap
        };
        var confirmation = new Window
        {
            Title = "Delete saved cook", Icon = Icon, Width = 405, SizeToContent = SizeToContent.Height, CanResize = false,
            CanMinimize = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Avalonia.Thickness(20), Spacing = 15,
                Children = { message, buttons } }
        };
        cancel.Click += (_, _) => confirmation.Close(false);
        delete.Click += (_, _) => confirmation.Close(true);
        confirmation.Opened += (_, _) => cancel.Focus();
        if (await confirmation.ShowDialog<bool>(this))
            await _viewModel.DeleteCookAsync(cook);
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs args)
    {
        if (_closeApproved)
            return;

        args.Cancel = true;
        if (_finishing)
            return;

        _finishing = true;
        try
        {
            if (await _viewModel.FinishBeforeCloseAsync())
            {
                _closeApproved = true;
                Close();
            }
        }
        finally
        {
            _finishing = false;
        }
    }
}
