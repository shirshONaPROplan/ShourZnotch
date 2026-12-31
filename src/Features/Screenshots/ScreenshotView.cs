using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using ShourZnotch.Core;
using ShourZnotch.Features.Tools;

namespace ShourZnotch.Features.Screenshots;

/// What the card can do with its screenshot.
interface IShotActions
{
    void Open(Shot shot);
    void ShowInFolder(Shot shot);
    void Copy(Shot shot, Action copied);
    void DragOut(DependencyObject source, Shot shot);
}

/// The card: the small picture and its words are one button (click opens, drag takes the file out),
/// with Copy and Show in folder beside it.
sealed class ScreenshotView : DockPanel
{
    public Shot Shot { get; }

    public ScreenshotView(Shot shot, IShotActions? actions)          // no actions: a sample scene
    {
        Shot = shot;
        Margin = new Thickness(8, 0, 12, 0);

        var side = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        Button? copy = null;
        copy = ToolsUi.Chip("Copy", () => actions?.Copy(shot, () => ((TextBlock)copy!.Content).Text = "Copied"));
        var folder = ToolsUi.Chip("Show in folder", () => actions?.ShowInFolder(shot));
        folder.Margin = new Thickness(0, 6, 0, 0);
        side.Children.Add(copy);
        side.Children.Add(folder);
        SetDock(side, Dock.Right);
        Children.Add(side.In(1));

        var content = new DockPanel { Margin = new Thickness(6, 0, 6, 0) };
        var picture = new Rectangle
        {
            Width = 96, Height = 60, RadiusX = 10, RadiusY = 10, Margin = new Thickness(0, 0, 12, 0),
            Fill = new ImageBrush(shot.Picture) { Stretch = Stretch.UniformToFill }, Stroke = Theme.Hairline, StrokeThickness = 1,
        };
        SetDock(picture, Dock.Left);
        content.Children.Add(picture);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(Theme.Text(shot.Title, 15, FontWeights.SemiBold));
        words.Children.Add(Theme.Text("Drag it out", 12.5, FontWeights.Normal, Theme.Secondary));
        content.Children.Add(words);

        // one button: anything that is not a button would have its mouse taken by the island itself
        var main = ToolsUi.Flat(content, () => actions?.Open(shot), "Open screenshot", 14);
        main.Height = 72;
        main.VerticalAlignment = VerticalAlignment.Center;
        main.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        main.Margin = new Thickness(0, 0, 8, 0);
        AutomationProperties.SetHelpText(main, "Click to open, or drag it into another program");

        Point? pressed = null;
        main.PreviewMouseLeftButtonDown += (_, e) => pressed = e.GetPosition(this);
        main.PreviewMouseLeftButtonUp += (_, _) => pressed = null;
        main.PreviewMouseMove += (_, e) =>
        {
            if (pressed is not { } from || e.LeftButton != MouseButtonState.Pressed) return;
            var moved = e.GetPosition(this) - from;
            if (Math.Abs(moved.X) < 6 && Math.Abs(moved.Y) < 6) return;
            pressed = null;
            main.ReleaseMouseCapture();
            actions?.DragOut(main, shot);
        };
        Children.Add(main.In(0));

        Arrive.On(this, () => new FrameworkElement[] { words, copy, folder });
        if (actions != null) Loaded += (_, _) => Land(picture);
    }

    /// The picture drops into the card, a little large and tilted, and settles.
    static void Land(FrameworkElement picture)
    {
        if (FrameClock.Reduced || Decor.Still) return;
        var scale = new ScaleTransform(1.35, 1.35);
        var tilt = new RotateTransform(-7);
        picture.RenderTransformOrigin = new Point(0.5, 0.5);
        picture.RenderTransform = new TransformGroup { Children = { scale, tilt } };
        var spring = new Spring(1, Springs.Swell) { Target = 0 };
        FrameClock.Run(dt =>
        {
            bool more = spring.Step(dt, 0.001);
            scale.ScaleX = scale.ScaleY = 1 + 0.35 * spring.Value;
            tilt.Angle = -7 * spring.Value;
            return more;
        });
    }
}
