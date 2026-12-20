using System.Windows;
using MistSiteMonitor.App.Services;
using MistSiteMonitor.App.ViewModels;
using MistSiteMonitor.Core.Browsers;
using MistSiteMonitor.Core.Logging;

namespace MistSiteMonitor.App.Views;

/// <summary>
/// First-run wizard. The API key is read straight from the PasswordBox here
/// (WPF deliberately doesn't allow binding to it) and handed to the view model.
/// </summary>
public partial class SetupWindow : Window
{
    private readonly IAppLogger _log;

    public SetupWindow(SetupViewModel viewModel, IAppLogger log)
    {
        InitializeComponent();
        ViewModel = viewModel;
        DataContext = viewModel;
        _log = log;
        Loaded += OnLoaded;
    }

    public SetupViewModel ViewModel { get; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        KeyBox.Focus();
        if (ViewModel.HasSavedKey)
        {
            ConnectButton.IsEnabled = false;
            await ViewModel.ConnectWithSavedKeyAsync();
            ConnectButton.IsEnabled = true;
        }
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        ConnectButton.IsEnabled = false;
        var ok = await ViewModel.ConnectAsync(KeyBox.Password);
        ConnectButton.IsEnabled = true;
        if (ok) KeyBox.Clear();
    }

    private void OpenApiPage_Click(object sender, RoutedEventArgs e)
    {
        if (!ShellLauncher.TryOpen(AppLinks.UptimeRobotApiSettings, _log, out var error) && error is not null)
            MessageBox.Show(this, error, "Mist Site Monitor", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void Back_Click(object sender, RoutedEventArgs e) => ViewModel.Back();

    private void Finish_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.CanFinish) DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
