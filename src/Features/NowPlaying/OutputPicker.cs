using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ShourZnotch.Core;
using ShourZnotch.Features.Audio;

namespace ShourZnotch.Features.NowPlaying;

/// "Play sound on": a back chevron and up to three output devices; the wheel shows the rest.
sealed class OutputPicker : Canvas
{
    const int Visible = 3;

    readonly StackPanel _rows = new();
    readonly Action<AudioOutput> _chosen;
    List<AudioOutput> _outputs = new();
    string _selected = "";
    int _first;

    public OutputPicker(Action back, Action<AudioOutput> chosen)
    {
        _chosen = chosen;
        Width = 371; Height = 204;

        var chevron = new global::System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M7,1 L1,7.5 L7,14"), Stroke = Theme.Primary, StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Width = 9, Height = 15,
        };
        var button = new ControlButton(chevron, 32, "Back", back).Button;
        SetLeft(button, 86); SetTop(button, 34);
        Children.Add(button);

        var heading = Theme.Text("Play sound on", 16, FontWeights.SemiBold);
        SetLeft(heading, 122); SetTop(heading, 39);
        Children.Add(heading);

        SetLeft(_rows, 14); SetTop(_rows, 92);
        Children.Add(_rows);
    }

    public void Show(IReadOnlyList<AudioOutput> outputs)
    {
        _outputs = outputs.ToList();
        _selected = _outputs.Find(o => o.IsDefault)?.Id ?? "";
        // start where the current device can be seen
        int at = _outputs.FindIndex(o => o.Id == _selected);
        _first = Math.Clamp(at - (Visible - 1), 0, Math.Max(0, _outputs.Count - Visible));
        Build();
    }

    /// Moves the tick at once, before Windows has switched.
    public void Tick(string id)
    {
        _selected = id;
        Build();
    }

    public void Scroll(int steps)
    {
        int first = Math.Clamp(_first + steps, 0, Math.Max(0, _outputs.Count - Visible));
        if (first == _first) return;
        _first = first;
        Build();
    }

    void Build()
    {
        _rows.Children.Clear();
        foreach (var output in _outputs.Skip(_first).Take(Visible))
        {
            var row = new DockPanel { Width = 319 };
            var icon = Theme.Icon(AudioGlyphs.ForDevice(output.Name), 16);
            icon.Margin = new Thickness(0, 0, 12, 0);
            DockPanel.SetDock(icon, Dock.Left);
            row.Children.Add(icon);
            var tick = Theme.Icon(output.Id == _selected ? "\uE73E" : "", 14);
            tick.Width = 20;
            DockPanel.SetDock(tick, Dock.Right);
            row.Children.Add(tick);
            row.Children.Add(Theme.Text(output.Name, 14, output.Id == _selected ? FontWeights.SemiBold : FontWeights.Normal));
            _rows.Children.Add(Row(row, output.Name, () => _chosen(output)));
        }
        if (_outputs.Count == 0)
        {
            var none = Theme.Text("No sound devices found", 14, FontWeights.Normal, Theme.Secondary);
            none.Margin = new Thickness(12, 8, 0, 0);
            _rows.Children.Add(none);
        }
    }

    /// A full-width row, 36 high, highlighted under the pointer.
    static Button Row(FrameworkElement content, string name, Action click)
    {
        var button = Theme.IconButton("", 1, 36, name, click);
        var background = new FrameworkElementFactory(typeof(Border), "bg");
        background.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        background.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        background.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = Theme.Hit(background) };
        var over = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        over.Setters.Add(new Setter(Border.BackgroundProperty, Theme.FillHover, "bg"));
        template.Triggers.Add(over);
        button.Template = template;
        button.Width = 343; button.Height = 36;
        button.Content = content;
        button.ToolTip = null;
        button.Focusable = false;
        return button;
    }
}
