using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace AegisDivina.App.Helpers;

/// <summary>
/// Manages the Windows notification-area tray icon with three actions: 显示界面, All Kills, and 退出.
/// </summary>
internal sealed class SystemTrayManager : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly Drawing.Icon? _ownedIcon;
    private bool _disposed;

    public SystemTrayManager(Action onShow, Action onAllKills, Action onExit)
    {
        ArgumentNullException.ThrowIfNull(onShow);
        ArgumentNullException.ThrowIfNull(onAllKills);
        ArgumentNullException.ThrowIfNull(onExit);

        _menu = new WinForms.ContextMenuStrip();
        _menu.Items.Add("显示界面", null, (_, _) => onShow());
        _menu.Items.Add("All Kills", null, (_, _) => onAllKills());
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add("退出", null, (_, _) => onExit());

        try
        {
            var res = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/AegisDivina.ico"));
            if (res is not null)
            {
                using var stream = res.Stream;
                _ownedIcon = new Drawing.Icon(stream, new Drawing.Size(16, 16));
            }
        }
        catch
        {
            _ownedIcon = null;
        }

        if (_ownedIcon is null)
        {
            try
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath))
                    _ownedIcon = Drawing.Icon.ExtractAssociatedIcon(exePath);
            }
            catch
            {
                _ownedIcon = null;
            }
        }

        _notifyIcon = new WinForms.NotifyIcon
        {
            Text = "Aegis Divina",
            Icon = _ownedIcon ?? Drawing.SystemIcons.Application,
            ContextMenuStrip = _menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => onShow();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { _notifyIcon.Visible = false; } catch { }
        try { _notifyIcon.Dispose(); } catch { }
        try { _menu.Dispose(); } catch { }
        try { _ownedIcon?.Dispose(); } catch { }
    }
}
