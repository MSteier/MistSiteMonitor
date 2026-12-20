using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace MistSiteMonitor.App;

public partial class App : Application
{
    private const string SingleInstanceName = @"Local\MistTechnologies.MistSiteMonitor";
    private Mutex? _singleInstance;
    private AppController? _controller;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Only one copy may run, so there is never duplicate background polling.
        _singleInstance = new Mutex(initiallyOwned: true, SingleInstanceName, out var createdNew);
        if (!createdNew)
        {
            MessageBox.Show(
                "Mist Site Monitor is already running.\n\nLook for its coloured dot in the system tray (next to the clock). " +
                "Double-click it to open the dashboard.",
                "Mist Site Monitor", MessageBoxButton.OK, MessageBoxImage.Information);
            _singleInstance.Dispose();
            _singleInstance = null;
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            _controller?.LogFatal(args.ExceptionObject as Exception);

        var startedByWindows = e.Args.Any(a => string.Equals(a, "--startup", StringComparison.OrdinalIgnoreCase));
        _controller = new AppController(this);
        _controller.Start(startedByWindows);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _controller?.Dispose();
        if (_singleInstance is not null)
        {
            try { _singleInstance.ReleaseMutex(); }
            catch (ApplicationException) { /* not owned */ }
            _singleInstance.Dispose();
        }
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _controller?.LogFatal(e.Exception);
        MessageBox.Show(
            "Something unexpected went wrong, but monitoring will keep running.\n\n" + e.Exception.Message +
            "\n\nDetails were written to the log (Settings > Open log folder).",
            "Mist Site Monitor", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
