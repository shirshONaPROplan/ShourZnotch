using System.Windows;
using System.Windows.Controls;

namespace ShourZnotch.Core;

/// One small page on how the island is used. No hints are drawn on the island itself.
sealed class HelpWindow : Window
{
    static HelpWindow? _open;

    static readonly (string Do, string Get)[] Lines =
    {
        ("Rest the pointer on it", "it opens what it is showing"),
        ("Click it", "it opens; click the album art to go to Spotify"),
        ("Press the time", "the panel: shelf and clipboard"),
        ("Scroll down on it", "the panel"),
        ("Drag a file onto it", "it goes on the shelf"),
        ("A new screenshot", "a card waits in the island: drag it out or click it to open"),
        ("Clipboard search and pins", "type in the Search box, Enter pastes the first match, Pin keeps an item"),
        ("Volume keys", "switch Volume on in Settings and ShourZnotch shows it instead of Windows' pop-up"),
        ("Hold Ctrl and go to it", "it stays solid and works over Chrome"),
        ("A small circle", "rest on it or click it to open its card"),
        ("The key mark", "Claude's changes in Revit wait for you: click to go there"),
        ("The USB mark", "a stick is in: click it, then Eject before pulling it out"),
        ("Right-click", "settings, pause alerts, quit"),
    };

    HelpWindow()
    {
        Title = "How to use ShourZnotch";
        SizeToContent = SizeToContent.Height;
        Width = 520;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var grid = new Grid { Margin = new Thickness(20, 14, 20, 18) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < Lines.Length; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var what = new TextBlock { Text = Lines[i].Do, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 12, 0), TextWrapping = TextWrapping.Wrap };
            var then = new TextBlock { Text = Lines[i].Get, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(what, i);
            Grid.SetRow(then, i);
            Grid.SetColumn(then, 1);
            grid.Children.Add(what);
            grid.Children.Add(then);
        }
        Content = grid;
        Closed += (_, _) => _open = null;
    }

    public static void ShowOnce()
    {
        if (_open == null) { _open = new HelpWindow(); _open.Show(); }
        _open.Activate();
    }
}
