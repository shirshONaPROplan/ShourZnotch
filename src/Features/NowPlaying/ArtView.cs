using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using ShourZnotch.Core;

namespace ShourZnotch.Features.NowPlaying;

/// The album art: the one shared element that travels from the island into the expanded view.
/// Its corner rounding and size belong to the host; a track change is animated inside it.
sealed class ArtView : Grid
{
    sealed class Face
    {
        public readonly Grid Root = new() { RenderTransformOrigin = new Point(0.5, 0.5) };
        public readonly ScaleTransform Scale = new(1, 1);
        public Face() => Root.RenderTransform = Scale;
    }

    readonly NowPlayingModel _model;
    readonly Face _back = new(), _front = new();
    readonly Motion _swap;
    ImageSource? _shown;

    public ArtView(NowPlayingModel model)
    {
        _model = model;
        Width = 60; Height = 60;
        Background = Theme.Black;      // hit-testable, so the wheel can tell that the pointer is over the art
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        Children.Add(_back.Root);
        Children.Add(_front.Root);
        _back.Root.Opacity = 0;
        _swap = new Motion(this, Step);
        _shown = model.Art;
        Fill(_front, _shown);
        model.Changed += OnChanged;
    }

    void OnChanged()
    {
        if (ReferenceEquals(_model.Art, _shown)) return;
        Fill(_back, _shown);
        Fill(_front, _model.Art);
        _shown = _model.Art;
        _swap.Start(0.22);
    }

    /// Old picture shrinks to 0.86 and fades in 160 ms; new one settles from 1.08 and fades in over 220 ms.
    void Step(double t)
    {
        double old = Motion.EaseOut(t / (0.16 / 0.22)), now = Motion.EaseOut(t);
        _back.Root.Opacity = 1 - old;
        _back.Scale.ScaleX = _back.Scale.ScaleY = Calm.On ? 1 : 1 - 0.14 * old;
        _front.Root.Opacity = now;
        _front.Scale.ScaleX = _front.Scale.ScaleY = Calm.On ? 1 : 1.08 - 0.08 * now;
        if (t >= 1) _back.Root.Children.Clear();
    }

    static void Fill(Face face, ImageSource? art)
    {
        face.Root.Children.Clear();
        if (art != null)
        {
            var brush = new ImageBrush(art) { Stretch = Stretch.UniformToFill };
            brush.Freeze();
            face.Root.Children.Add(new Rectangle { Fill = brush });
        }
        else
        {
            face.Root.Children.Add(new Rectangle { Fill = Theme.Fill });
            face.Root.Children.Add(Theme.Icon("\uE8D6", 26, Theme.Secondary));
        }
    }
}

/// The small round art in a detached circle.
sealed class MinimalArt : Grid
{
    public MinimalArt(NowPlayingModel model)
    {
        Width = 34; Height = 34;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        var disc = new Ellipse { Margin = new Thickness(4) };
        var note = Theme.Icon("\uE8D6", 14, Theme.Secondary);
        Children.Add(disc);
        Children.Add(note);
        Children.Add(new SongRing(model, 33, 2.2));
        ImageSource? shown = null;
        void Update()
        {
            if (model.Art != null && ReferenceEquals(model.Art, shown)) return;
            shown = model.Art;
            if (shown == null) disc.Fill = Theme.Fill;
            else
            {
                var brush = new ImageBrush(shown) { Stretch = Stretch.UniformToFill };
                brush.Freeze();
                disc.Fill = brush;
            }
            note.Visibility = shown == null ? Visibility.Visible : Visibility.Collapsed;
        }
        Update();
        model.Changed += Update;
    }
}
