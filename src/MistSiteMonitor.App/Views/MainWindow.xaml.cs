using System.Windows;
using MistSiteMonitor.App.ViewModels;

namespace MistSiteMonitor.App.Views;

public partial class MainWindow : Window
{
    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
