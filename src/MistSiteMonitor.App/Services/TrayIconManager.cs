using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using MistSiteMonitor.Core.Status;
using Forms = System.Windows.Forms;

namespace MistSiteMonitor.App.Services;

/// <summary>
/// System-tray icon: a green / red / amber dot matching overall health,
/// a right-click menu, double-click to open, and Windows notifications.
/// </summary>
public sealed class TrayIconManager : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Icon _green;
    private readonly Icon _red;
    private readonly Icon _amber;
    private bool _disposed;
    private bool _hintShown;

    public TrayIconManager(Action showApplication, Action refreshNow, Action openDashboard, Action exit)
    {
        _green = CreateDot(Color.FromArgb(34, 197, 94));
        _red = CreateDot(Color.FromArgb(239, 68, 68));
        _amber = CreateDot(Color.FromArgb(245, 158, 11));

        var menu = new Forms.ContextMenuStrip();
        var show = new Forms.ToolStripMenuItem("Show Application", null, (_, _) => showApplication());
        show.Font = new Font(show.Font, FontStyle.Bold);
        menu.Items.Add(show);
        menu.Items.Add(new Forms.ToolStripMenuItem("Refresh Now", null, (_, _) => refreshNow()));
        menu.Items.Add(new Forms.ToolStripMenuItem("Open UptimeRobot Dashboard", null, (_, _) => openDashboard()));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(new Forms.ToolStripMenuItem("Exit", null, (_, _) => exit()));

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _amber,
            Text = "Mist Site Monitor - starting",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _notifyIcon.DoubleClick += (_, _) => showApplication();
        _notifyIcon.BalloonTipClicked += (_, _) => showApplication();
    }

    public void SetHealth(OverallHealth health, string headline)
    {
        if (_disposed) return;
        _notifyIcon.Icon = health switch
        {
            OverallHealth.Operational => _green,
            OverallHealth.Outage => _red,
            _ => _amber,
        };
        var text = "Mist Site Monitor - " + headline;
        _notifyIcon.Text = text.Length > 63 ? text[..63] : text; // Windows tooltip limit
    }

    public void ShowNotification(string title, string body, bool isAlert)
    {
        if (_disposed) return;
        _notifyIcon.ShowBalloonTip(10_000, title, body, isAlert ? Forms.ToolTipIcon.Error : Forms.ToolTipIcon.Info);
    }

    /// <summary>Tells the user once per session where the app went when the window is closed.</summary>
    public void ShowStillRunningHint()
    {
        if (_hintShown) return;
        _hintShown = true;
        ShowNotification("Mist Site Monitor is still running",
            "Monitoring continues in the system tray. Double-click the icon to open it, or right-click to exit.", false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip?.Dispose();
        _notifyIcon.Dispose();
        _green.Dispose();
        _red.Dispose();
        _amber.Dispose();
    }

    private static Icon CreateDot(Color color)
    {
        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var fill = new SolidBrush(color);
            g.FillEllipse(fill, 3, 3, 26, 26);
            using var ring = new Pen(Color.FromArgb(230, 255, 255, 255), 2f);
            g.DrawEllipse(ring, 3, 3, 26, 26);
        }

        var handle = bitmap.GetHicon();
        try
        {
            using var temporary = Icon.FromHandle(handle);
            return (Icon)temporary.Clone(); // owns its own copy of the handle
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr handle);
}
