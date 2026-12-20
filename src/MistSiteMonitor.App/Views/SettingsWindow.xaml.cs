using System.Windows;
using MistSiteMonitor.App.Services;
using MistSiteMonitor.App.ViewModels;
using MistSiteMonitor.Core.Browsers;
using MistSiteMonitor.Core.Logging;

namespace MistSiteMonitor.App.Views;

public partial class SettingsWindow : Window
{
    private readonly IAppLogger _log;

    public SettingsWindow(SettingsViewModel viewModel, IAppLogger log)
    {
        InitializeComponent();
        ViewModel = viewModel;
        DataContext = viewModel;
        _log = log;
    }

    public SettingsViewModel ViewModel { get; }

    private async void TestKey_Click(object sender, RoutedEventArgs e)
    {
        IsEnabled = false;
        try { await ViewModel.TestAndLoadAsync(KeyBox.Password); }
        finally { IsEnabled = true; }
    }

    private async void SaveKey_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(KeyBox.Password))
        {
            MessageBox.Show(this, "Paste the new API key into the box first.", "Mist Site Monitor",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        IsEnabled = false;
        try
        {
            if (await ViewModel.SaveKeyAsync(KeyBox.Password)) KeyBox.Clear();
        }
        finally { IsEnabled = true; }
    }

    private void RemoveKey_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this,
            "Remove the saved UptimeRobot API key from Windows Credential Manager?\n\n" +
            "The dashboard will stop updating until you save a new key.",
            "Remove API key", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes) ViewModel.RemoveKey();
    }

    private async void LoadMonitors_Click(object sender, RoutedEventArgs e)
    {
        IsEnabled = false;
        try { await ViewModel.TestAndLoadAsync(KeyBox.Password); }
        finally { IsEnabled = true; }
    }

    private void OpenApiPage_Click(object sender, RoutedEventArgs e)
    {
        if (!ShellLauncher.TryOpen(AppLinks.UptimeRobotApiSettings, _log, out var error) && error is not null)
            MessageBox.Show(this, error, "Mist Site Monitor", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e) => ShellLauncher.OpenFolder(ViewModel.LogFolder, _log);

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var problem = ViewModel.Validate();
        if (problem is not null)
        {
            MessageBox.Show(this, problem, "Mist Site Monitor", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
