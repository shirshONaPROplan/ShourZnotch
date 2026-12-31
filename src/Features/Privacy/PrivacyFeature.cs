using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ShourZnotch.Core;

namespace ShourZnotch.Features.Privacy;

/// A green dot while the microphone is in use, a blue one for the camera, a gold one for location, stacked at the
/// left of the island. Never an alert.
public sealed class PrivacyFeature : IslandFeature
{
    FeatureContext? _context;
    CapabilityWatcher? _watcher;

    public override string Id => "privacy";
    public override string Name => "Microphone, camera and location dots";
    public override string Description => "A green dot shows that the microphone is in use, a blue one the camera, a gold one your location.";
    public override int Order => 25;

    public override void Start(FeatureContext context)
    {
        _context = context;
        CapabilityWatcher? watcher = null;
        watcher = new CapabilityWatcher((microphone, camera, location) => context.Ui(() =>
        {
            if (ReferenceEquals(watcher, _watcher)) Show(context.Island, microphone != null, camera != null, location != null);
        }), context.Log);
        _watcher = watcher;
    }

    internal static void Show(IIslandHost island, bool microphone, bool camera, bool location)
    {
        island.SetIndicator("mic", microphone ? Theme.Green : null);
        island.SetIndicator("camera", camera ? Theme.Blue : null);
        island.SetIndicator("location", location ? Theme.Gold : null);
    }

    public override void Stop()
    {
        _watcher?.Dispose();
        _watcher = null;
        if (_context != null) Show(_context.Island, false, false, false);
        _context = null;
    }

    public override FrameworkElement CreateSettingsView(FeatureContext context)
    {
        var microphone = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
        var camera = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
        var location = new TextBlock { TextWrapping = TextWrapping.Wrap };
        void Refresh()
        {
            microphone.Text = $"Microphone: {ConsentStore.Now("microphone") ?? "not in use"}";
            camera.Text = $"Camera: {ConsentStore.Now("webcam") ?? "not in use"}";
            location.Text = $"Location: {ConsentStore.Now("location") ?? "not in use"}";
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) => Refresh();
        var panel = new StackPanel();
        panel.Loaded += (_, _) => { Refresh(); timer.Start(); };
        panel.Unloaded += (_, _) => timer.Stop();
        panel.Children.Add(microphone);
        panel.Children.Add(camera);
        panel.Children.Add(location);
        Refresh();
        return panel;
    }
}
