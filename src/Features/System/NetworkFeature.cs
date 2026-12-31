using System.Windows.Threading;
using ShourZnotch.Core;
using Windows.Networking.Connectivity;

namespace ShourZnotch.Features.Computer;

readonly record struct NetworkState(bool Online, string Name, bool Wireless);

public sealed class NetworkFeature : IslandFeature
{
    FeatureContext? _ctx;
    DispatcherTimer? _settle;
    NetworkStatusChangedEventHandler? _handler;
    NetworkState _last;

    public override string Id => "network";
    public override string Name => "Network";
    public override string Description => "Says so beside the island when the internet is lost.";
    public override int Order => 220;

    public override void Start(FeatureContext context)
    {
        _ctx = context;
        _last = Read();
        _settle = new DispatcherTimer(DispatcherPriority.Normal, context.Dispatcher) { Interval = TimeSpan.FromSeconds(1.5) };
        _settle.Tick += (_, _) => { _settle?.Stop(); Log.Try("network", Check); };
        _handler = _ => context.Ui(() => { _settle?.Stop(); _settle?.Start(); });
        NetworkInformation.NetworkStatusChanged += _handler;
    }

    public override void Stop()
    {
        if (_handler != null) NetworkInformation.NetworkStatusChanged -= _handler;
        _handler = null;
        _settle?.Stop(); _settle = null;
        _ctx = null;
    }

    internal static NetworkState Read()
    {
        try
        {
            var profile = NetworkInformation.GetInternetConnectionProfile();
            if (profile == null || profile.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.InternetAccess) return new(false, "", false);
            return new(true, profile.ProfileName ?? "", profile.IsWlanConnectionProfile || profile.IsWwanConnectionProfile);
        }
        catch (Exception) { return new(false, "", false); }
    }

    void Check()
    {
        if (_ctx == null) return;
        var now = Read();
        if (now.Online == _last.Online && now.Name == _last.Name) return;
        _last = now;
        _ctx.Log(now.Online ? "Network: connected" : "Network: no internet");
        if (!now.Online) _ctx.Island.ShowBeside(NoInternet);      // getting connected is not worth a word
    }

    static readonly SideNote NoInternet = new("\uF384", "No internet");

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        yield return new DemoScene { Name = "network-offline-note", State = IslandState.Idle, Beside = NoInternet };
    }
}
