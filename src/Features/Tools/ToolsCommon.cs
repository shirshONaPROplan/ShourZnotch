using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ShourZnotch.Core;

// Note for anyone editing this folder: inside ShourZnotch.Features.* the name "System" can also mean the
// namespace ShourZnotch.Features.System, so always use "using" lines instead of writing System.Something in code.

namespace ShourZnotch.Features.Tools;

/// Small controls shared by the tool pages. Everything is dark and made for the black island.
static class ToolsUi
{
    public static readonly Brush Selected = Theme.Freeze(Color.FromArgb(0x40, 0x0A, 0x84, 0xFF));
    public static readonly Brush BlueBrush = Theme.Freeze(Theme.Blue);
    public static readonly Brush OrangeBrush = Theme.Freeze(Theme.Orange);
    public static readonly Brush OrangeFill = Theme.Freeze(Color.FromArgb(0x3D, 0xFF, 0x9F, 0x0A));
    public static readonly Brush RedBrush = Theme.Freeze(Theme.Red);
    public static readonly Brush GreenBrush = Theme.Freeze(Theme.Green);
    public static readonly Brush Card = Theme.Freeze(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
    public static readonly Brush Solid = Theme.Freeze(Color.FromRgb(0x2C, 0x2C, 0x2E));

    public static TextBlock Wrapped(string text, double size, Brush? brush = null)
    {
        var t = Theme.Text(text, size, FontWeights.Normal, brush ?? Theme.Secondary);
        t.TextWrapping = TextWrapping.Wrap;
        return t;
    }

    public static TextBlock Centred(string text, double size = 13)
    {
        var t = Wrapped(text, size);
        t.TextAlignment = TextAlignment.Center;
        t.HorizontalAlignment = HorizontalAlignment.Center;
        t.VerticalAlignment = VerticalAlignment.Center;
        t.MaxWidth = 380;
        return t;
    }

    /// A button with any content: rounded background, lighter on hover, dimmer while pressed.
    public static Button Flat(FrameworkElement content, Action click, string name, double radius = 10, Brush? background = null, bool focusable = false)
    {
        var bg = new FrameworkElementFactory(typeof(Border)) { Name = "bg" };
        bg.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        bg.SetValue(Border.BackgroundProperty, background ?? Brushes.Transparent);
        var hover = new FrameworkElementFactory(typeof(Border)) { Name = "hover" };
        hover.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        hover.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, new TemplateBindingExtension(Control.VerticalContentAlignmentProperty));
        hover.AppendChild(presenter);
        bg.AppendChild(hover);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = Theme.Hit(bg) };
        var over = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        over.Setters.Add(new Setter(Border.BackgroundProperty, Theme.Fill, "hover"));
        template.Triggers.Add(over);
        var down = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
        down.Setters.Add(new Setter(UIElement.OpacityProperty, 0.6, "bg"));
        template.Triggers.Add(down);
        var off = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        off.Setters.Add(new Setter(UIElement.OpacityProperty, 0.4, "bg"));
        template.Triggers.Add(off);
        var button = new Button
        {
            Content = content, Template = template, Focusable = focusable, FocusVisualStyle = null, Cursor = Cursors.Hand,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(button, name);
        button.Click += (_, e) => { e.Handled = true; click(); };
        Dip.On(button);
        return button;
    }

    /// Small filled pill with a label.
    public static Button Chip(string text, Action click, Brush? background = null, Brush? foreground = null, double height = 28)
    {
        var label = Theme.Text(text, 12.5, FontWeights.SemiBold, foreground);
        label.Margin = new Thickness(11, 0, 11, 0);
        var b = Flat(label, click, text, height / 2, background ?? Theme.Fill);
        b.Height = height;
        return b;
    }

    /// Round button with a glyph.
    public static Button Round(string glyph, double diameter, Brush background, Brush foreground, string name, Action click)
    {
        var b = Flat(Theme.Icon(glyph, diameter * 0.4, foreground), click, name, diameter / 2, background);
        b.Width = b.Height = diameter;
        b.ToolTip = name;
        return b;
    }

    /// A dark text box with a hint that shows while it is empty.
    public static (FrameworkElement View, TextBox Box) Input(string hint, double height = 36, bool multiline = false)
    {
        var box = new TextBox
        {
            Background = Brushes.Transparent, Foreground = Theme.Primary, BorderThickness = new Thickness(0),
            CaretBrush = Theme.Primary, SelectionBrush = BlueBrush, FontFamily = Theme.Body, FontSize = 14,
            Padding = new Thickness(0), FocusVisualStyle = null,
            VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
        };
        if (multiline)
        {
            box.AcceptsReturn = true;
            box.TextWrapping = TextWrapping.Wrap;
            box.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
        }
        var host = new FrameworkElementFactory(typeof(ScrollViewer)) { Name = "PART_ContentHost" };
        host.SetValue(UIElement.FocusableProperty, false);
        host.SetValue(Control.VerticalContentAlignmentProperty, new TemplateBindingExtension(Control.VerticalContentAlignmentProperty));
        box.Template = new ControlTemplate(typeof(TextBox)) { VisualTree = host };
        AutomationProperties.SetName(box, hint);

        var label = Theme.Text(hint, 14, FontWeights.Normal, Theme.Secondary);
        label.IsHitTestVisible = false;
        label.Margin = new Thickness(2, 0, 0, 0);
        label.VerticalAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center;
        box.TextChanged += (_, _) => label.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        var grid = new Grid();
        grid.Children.Add(label);
        grid.Children.Add(box);
        var border = new Border
        {
            Child = grid, Background = Theme.Fill, CornerRadius = new CornerRadius(multiline ? 16 : height / 2),
            Padding = multiline ? new Thickness(14, 12, 14, 12) : new Thickness(14, 0, 14, 0),
        };
        if (!multiline) border.Height = height;
        border.Cursor = Cursors.IBeam;
        border.MouseLeftButtonDown += (_, e) => { e.Handled = true; box.Focus(); };
        return (border, box);
    }

    /// A vertically scrolling area without a scroll bar; the bottom fades while there is more below.
    public static ScrollViewer Scroll(FrameworkElement content)
    {
        var viewer = new ScrollViewer
        {
            Content = content, Focusable = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        bool faded = false;
        viewer.ScrollChanged += (_, _) =>
        {
            bool more = viewer.VerticalOffset < viewer.ScrollableHeight - 1;
            if (more == faded || viewer.ActualHeight < 20) return;
            faded = more;
            viewer.OpacityMask = more
                ? new LinearGradientBrush(new GradientStopCollection
                  {
                      new(Colors.Black, 0), new(Colors.Black, 1 - 18 / viewer.ActualHeight), new(Color.FromArgb(0x30, 0, 0, 0), 1),
                  }, new Point(0, 0), new Point(0, 1))
                : null;
        };
        return viewer;
    }

    /// Calls attach while the view is on screen and detach when it has really gone.
    public static void WhileShown(FrameworkElement view, Action attach, Action detach)
    {
        bool on = false;
        view.Loaded += (_, _) => { if (!on) { on = true; attach(); } };
        view.Unloaded += (_, _) => { if (on && !view.IsLoaded) { on = false; detach(); } };
    }

    public static string Ago(DateTime then, DateTime now)
    {
        var span = now - then;
        if (span.TotalSeconds < 45) return "just now";
        if (span.TotalMinutes < 60) return $"{Math.Max(1, (int)Math.Round(span.TotalMinutes))} min ago";
        if (span.TotalHours < 24) return $"{(int)span.TotalHours} h ago";
        return $"{(int)span.TotalDays} d ago";
    }
}

/// Saving through a temporary file, so that a crash half way never leaves a broken file behind.
static class SafeFile
{
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static void WriteText(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, true);
    }

    public static void Save<T>(string path, T value) => WriteText(path, JsonSerializer.Serialize(value, Options));

    /// Missing file = null. A damaged file is renamed to .bad and also gives null.
    public static T? Load<T>(string path, Action<string> log) where T : class
    {
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options); }
        catch (JsonException ex)
        {
            log($"{Path.GetFileName(path)} is damaged and was set aside: {ex.Message}");
            try { File.Move(path, path + ".bad", true); } catch (IOException) { }
            return null;
        }
    }
}

static class ToolsNative
{
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int process);
    [DllImport("user32.dll")] public static extern bool LockWorkStation();
    [DllImport("user32.dll")] public static extern bool AddClipboardFormatListener(nint window);
    [DllImport("user32.dll")] public static extern bool RemoveClipboardFormatListener(nint window);
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] public static extern bool PlaySound(string sound, nint module, uint flags);
    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint count, Input[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)]
    public struct KeyboardInput { public ushort Key, Scan; public uint Flags, Time; public nint Extra; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MouseInput { public int X, Y; public uint Data, Flags, Time; public nint Extra; }

    [StructLayout(LayoutKind.Explicit)]
    public struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;       // the larger member: it gives the union its size
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Input { public uint Type; public InputUnion Data; }

    public const int VK_CONTROL = 0x11;
    const ushort VK_V = 0x56;
    const uint INPUT_KEYBOARD = 1, KEYEVENTF_KEYUP = 2;

    public static Input[] CtrlV()
    {
        static Input Key(ushort key, bool up) => new()
        {
            Type = INPUT_KEYBOARD,
            Data = new InputUnion { Keyboard = new KeyboardInput { Key = key, Flags = up ? KEYEVENTF_KEYUP : 0 } },
        };
        return new[] { Key((ushort)VK_CONTROL, false), Key(VK_V, false), Key(VK_V, true), Key((ushort)VK_CONTROL, true) };
    }

    /// True when the window in front belongs to ShourZnotch itself (a paste would go to us).
    public static bool OwnWindowInFront()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out uint process);
        return process == Environment.ProcessId;
    }
}
