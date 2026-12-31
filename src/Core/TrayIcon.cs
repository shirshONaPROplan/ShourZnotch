using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace ShourZnotch.Core;

/// Tray icon and the one menu used by the tray and by right-clicking the island.
sealed class TrayIcon : IDisposable
{
    readonly Forms.NotifyIcon _icon;
    readonly Forms.ContextMenuStrip _menu = new();
    readonly Drawing.Icon _image;

    public TrayIcon(GeneralSettings general, Func<bool> paused)
    {
        _image = Draw();
        var open = new Forms.ToolStripMenuItem("Open ShourZnotch", null, (_, _) => OpenRequested?.Invoke());
        var pause = new Forms.ToolStripMenuItem("Pause alerts for 1 hour", null, (_, _) => PauseRequested?.Invoke(!paused()));
        var pill = new Forms.ToolStripMenuItem("Pill", null, (_, _) => LookRequested?.Invoke(IslandLook.Pill));
        var notch = new Forms.ToolStripMenuItem("Notch", null, (_, _) => LookRequested?.Invoke(IslandLook.Notch));
        var look = new Forms.ToolStripMenuItem("Look", null, pill, notch);
        var settings = new Forms.ToolStripMenuItem("Settings", null, (_, _) => SettingsRequested?.Invoke());
        var help = new Forms.ToolStripMenuItem("How to use ShourZnotch", null, (_, _) => HelpRequested?.Invoke());
        var quit = new Forms.ToolStripMenuItem("Quit", null, (_, _) => QuitRequested?.Invoke());
        _menu.Items.AddRange(new Forms.ToolStripItem[] { open, pause, look, settings, help, new Forms.ToolStripSeparator(), quit });
        _menu.Opening += (_, _) =>
        {
            pause.Text = paused() ? "Resume alerts" : "Pause alerts for 1 hour";
            pill.Checked = general.Look == IslandLook.Pill;
            notch.Checked = general.Look == IslandLook.Notch;
        };
        _menu.Closed += (_, _) => MenuClosed?.Invoke();

        _icon = new Forms.NotifyIcon { Icon = _image, Text = "ShourZnotch", ContextMenuStrip = _menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) OpenRequested?.Invoke(); };
    }

    public event Action? OpenRequested;
    public event Action<bool>? PauseRequested;
    public event Action<IslandLook>? LookRequested;
    public event Action? SettingsRequested;
    public event Action? QuitRequested;
    public event Action? HelpRequested;
    public event Action? MenuClosed;

    public void ShowMenu() => _menu.Show(Forms.Cursor.Position);

    /// A small black pill with a white edge.
    static Drawing.Icon Draw()
    {
        using var bitmap = new Drawing.Bitmap(32, 32);
        using (var g = Drawing.Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var path = new Drawing.Drawing2D.GraphicsPath();
            var box = new Drawing.RectangleF(1.5f, 9f, 29f, 14f);
            path.AddArc(box.Left, box.Top, box.Height, box.Height, 90, 180);
            path.AddArc(box.Right - box.Height, box.Top, box.Height, box.Height, 270, 180);
            path.CloseFigure();
            g.FillPath(Drawing.Brushes.Black, path);
            using var pen = new Drawing.Pen(Drawing.Color.White, 2f);
            g.DrawPath(pen, path);
        }
        nint handle = bitmap.GetHicon();
        using var temporary = Drawing.Icon.FromHandle(handle);
        var icon = (Drawing.Icon)temporary.Clone();
        Native.DestroyIcon(handle);
        return icon;
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
        _image.Dispose();
    }
}
