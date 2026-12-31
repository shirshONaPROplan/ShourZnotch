using System.IO;
using System.Windows.Threading;
using ShourZnotch.Features.Audio;

namespace ShourZnotch.Core;

// Nothing here installs a hook, presses a key or touches the real volume: VolumeKeys is never started.
static partial class LogicMain
{
    /// A pretend sound device. Grain > 0: it can only stand on multiples of it.
    sealed class PretendVolume : IAudioEndpointVolume
    {
        public float Level, Grain, Asked;
        public bool Muted, Stuck;     // Stuck: takes a new level but goes on reporting the old one
        public int Result;
        public Guid By;
        public readonly List<string> Calls = new();

        public int GetMasterVolumeLevelScalar(out float level) { level = Level; return Result; }
        public int GetMute(out bool mute) { mute = Muted; return Result; }
        public int SetMasterVolumeLevelScalar(float level, ref Guid context)
        {
            Calls.Add("level"); By = context;
            Asked = level;
            if (!Stuck) Level = Grain > 0 ? MathF.Round(level / Grain) * Grain : level;
            return Result;
        }
        public int SetMute(bool mute, ref Guid context)
        {
            Calls.Add("mute"); By = context;
            int said = Muted == mute ? 1 : Result;      // Windows answers 1 when there was nothing to change
            Muted = mute;
            return said;
        }

        public int RegisterControlChangeNotify(IAudioEndpointVolumeCallback callback) => 0;
        public int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback callback) => 0;
        public int GetChannelCount(out int count) { count = 2; return 0; }
        public int SetMasterVolumeLevel(float db, ref Guid context) => 0;
        public int GetMasterVolumeLevel(out float db) { db = 0; return 0; }
        public int SetChannelVolumeLevel(int channel, float db, ref Guid context) => 0;
        public int SetChannelVolumeLevelScalar(int channel, float level, ref Guid context) => 0;
        public int GetChannelVolumeLevel(int channel, out float db) { db = 0; return 0; }
        public int GetChannelVolumeLevelScalar(int channel, out float level) { level = 0; return 0; }
    }

    static partial void VolumeKeyTests()
    {
        GateTests();
        QueueTests();
        StepTests();
        VolumeFeedbackTests();
    }

    static void GateTests()
    {
        const int mute = KeyGate.Mute, down = KeyGate.Down, up = KeyGate.Up;
        var fine = new GateFlags(On: true, Healthy: true, Oldest: -1, Full: false, IslandState.Idle);
        const long t = 100_000;
        // one press on a fresh gate
        KeyAnswer Press(int key, GateFlags flags) => new KeyGate().Decide(key, true, t, flags);

        Check("keys: volume up is taken", Press(up, fine), new KeyAnswer(true, VolumeCommand.Up));
        Check("keys: volume down is taken", Press(down, fine), new KeyAnswer(true, VolumeCommand.Down));
        Check("keys: mute is taken", Press(mute, fine), new KeyAnswer(true, VolumeCommand.Mute));
        Check("keys: any other key is left alone", (Press(0x41, fine), Press(0xB3, fine)), (new KeyAnswer(false), new KeyAnswer(false)));
        Check("keys: switched off, Windows has them", Press(up, fine with { On = false }), new KeyAnswer(false));
        Check("keys: sound failing, Windows has them", Press(up, fine with { Healthy = false }), new KeyAnswer(false));
        Check("keys: no room in the queue, Windows has them", Press(up, fine with { Full = true }), new KeyAnswer(false));
        Check("keys: something 500 ms old is still fine", Press(up, fine with { Oldest = t - 500 }).Swallow, true);
        Check("keys: something older lets them through", Press(up, fine with { Oldest = t - 501 }), new KeyAnswer(false));

        var states = Enum.GetValues<IslandState>();
        Check("keys: taken in these states only", string.Join(" ", states.Where(s => Press(up, fine with { State = s }).Swallow)),
            "Line Idle Compact AlertWide AlertExpanded");
        Check("keys: the hook is wanted in every state but hidden", string.Join(" ", states.Where(s => !KeyGate.HookWanted(true, s))), "Hidden");
        Check("keys: and never when switched off", states.Any(s => KeyGate.HookWanted(false, s)), false);

        var gate = new KeyGate();
        KeyAnswer Key(int key, bool pressed, long at, GateFlags flags) => gate.Decide(key, pressed, at, flags);
        var shut = fine with { State = IslandState.Panel };

        Key(up, true, t, fine);
        Check("keys: the release of a taken press is taken", Key(up, false, t + 50, fine), new KeyAnswer(true));
        Check("keys: a release with no press is not", Key(up, false, t + 60, fine), new KeyAnswer(false));
        Key(up, true, t + 100, shut);
        Check("keys: nor the release of a press Windows got, though the gate is open again", Key(up, false, t + 150, fine), new KeyAnswer(false));
        Key(up, true, t + 200, fine);
        Check("keys: a taken release stays taken when the gate has shut", Key(up, false, t + 250, shut), new KeyAnswer(true));

        Key(down, true, t + 300, shut);
        Check("keys: held, Windows keeps the repeats it began with", Key(down, true, t + 800, fine), new KeyAnswer(false));
        Check("keys: and the release", Key(down, false, t + 850, fine), new KeyAnswer(false));
        Key(down, true, t + 900, fine);
        Check("keys: held, a repeat acts again", Key(down, true, t + 1400, fine), new KeyAnswer(true, VolumeCommand.Down));
        Check("keys: the gate shuts while held, Windows takes over", Key(down, true, t + 1430, shut), new KeyAnswer(false));
        Check("keys: and keeps it", Key(down, true, t + 1460, fine), new KeyAnswer(false));
        Check("keys: release and all", Key(down, false, t + 1500, fine), new KeyAnswer(false));

        Key(mute, true, t + 2000, fine);
        Check("keys: held mute is swallowed without toggling again", Key(mute, true, t + 2500, fine), new KeyAnswer(true));
        Check("keys: and its release", Key(mute, false, t + 2550, fine), new KeyAnswer(true));
        Check("keys: the next press toggles", Key(mute, true, t + 2600, fine), new KeyAnswer(true, VolumeCommand.Mute));
        Check("keys: a lost release does not deaden the next press", Key(mute, true, t + 9000, fine), new KeyAnswer(true, VolumeCommand.Mute));
        gate.Reset();
        Check("keys: after the hook was out, nothing is remembered", Key(mute, false, t + 9100, fine), new KeyAnswer(false));
        gate.AlreadyDown(up, t + 10_000);
        Check("keys: held when the hook went in: left to Windows",
            (Key(up, true, t + 10_100, fine), Key(up, false, t + 10_200, fine)), (new KeyAnswer(false), new KeyAnswer(false)));
    }

    static void QueueTests()
    {
        var ring = new CommandRing();
        Check("queue: empty", (ring.Oldest, ring.Peek(out _), ring.Full), (-1L, false, false));
        ring.Add(VolumeCommand.Up, 1000);
        ring.Add(VolumeCommand.Mute, 1400);
        Check("queue: first in, first out", (ring.Peek(out var first), first), (true, VolumeCommand.Up));
        // the sound thread is stuck in that command: it stays the oldest, and so the keys go to Windows
        Check("queue: a command being done still counts", ring.Oldest, 1000L);
        var fine = new GateFlags(true, true, ring.Oldest, ring.Full, IslandState.Idle);
        Check("queue: a stale queue lets the key through", new KeyGate().Decide(KeyGate.Up, true, 1501, fine).Swallow, false);
        ring.Done();
        Check("queue: then the next is the oldest", ring.Oldest, 1400L);
        ring.Done();
        Check("queue: drained", ring.Oldest, -1L);
        for (int i = 0; i < CommandRing.Size; i++) ring.Add(VolumeCommand.Down, 2000 + i);
        Check("queue: full", (ring.Full, ring.Oldest), (true, 2000L));
        ring.Done();
        Check("queue: room again", ring.Full, false);
    }

    static void StepTests()
    {
        int Percent(float level) => (int)Math.Round(level * 100);
        Check("step: 31% up gives 32%", Percent(VolumeStep.Next(0.31f, true)), 32);
        Check("step: 31% down gives 30%", Percent(VolumeStep.Next(0.31f, false)), 30);
        Check("step: an even step moves a whole one", (Percent(VolumeStep.Next(0.32f, true)), Percent(VolumeStep.Next(0.32f, false))), (34, 30));
        Check("step: the ends", (Percent(VolumeStep.Next(1, true)), Percent(VolumeStep.Next(0, false)), Percent(VolumeStep.Next(0.01f, false))), (100, 0, 0));
        float level = 0;
        int presses = 0;
        while (level < 1 && presses < 200) { level = VolumeStep.Next(level, true); presses++; }
        Check("step: 50 presses from silent to full", presses, 50);
        while (level > 0 && presses < 400) { level = VolumeStep.Next(level, false); presses++; }
        Check("step: and 50 back", presses, 100);

        var own = Guid.NewGuid();
        int told = 0;
        (int, bool, int) Do(PretendVolume device, VolumeCommand command)
        {
            var (now, muted, push) = VolumeStep.Apply(device, command, ref own, () => told++);
            return (Percent(now), muted, push);
        }

        var v = new PretendVolume { Level = 0.31f };
        Check("key: up", Do(v, VolumeCommand.Up), (32, false, 1));
        Check("key: marked as ours", (v.By == own, told), (true, 1));
        Check("key: down", Do(v, VolumeCommand.Down), (30, false, -1));
        Check("key: mute", (Do(v, VolumeCommand.Mute), v.Muted), ((30, true, 0), true));
        Check("key: down keeps it muted", Do(v, VolumeCommand.Down), (28, true, -1));
        Check("key: up unmutes", (Do(v, VolumeCommand.Up), v.Muted), ((30, false, 1), false));
        Do(v, VolumeCommand.Mute);
        Check("key: mute toggles back", (Do(v, VolumeCommand.Mute), v.Muted), ((30, false, 0), false));
        told = 0; v.Calls.Clear(); v.Muted = true;
        Do(v, VolumeCommand.Up);
        Check("key: every change is announced first", (told, string.Join(" ", v.Calls)), (2, "level mute"));

        Check("key: up at 100% still says it was pushed", Do(new PretendVolume { Level = 1 }, VolumeCommand.Up), (100, false, 1));
        Check("key: down at 0% too", Do(new PretendVolume { Level = 0 }, VolumeCommand.Down), (0, false, -1));
        var coarse = new PretendVolume { Level = 0.30f, Grain = 0.06f };
        Check("key: a device with coarse steps still goes up", Do(coarse, VolumeCommand.Up).Item1 > 30, true);
        int was = Percent(coarse.Level);
        Check("key: and down", Do(coarse, VolumeCommand.Down).Item1 < was, true);
        var stuck = new PretendVolume { Level = 0.30f, Stuck = true };
        Do(stuck, VolumeCommand.Up);
        Check("key: a level that never reads as changed is not walked up to full", Percent(stuck.Asked), 38);
        Do(stuck, VolumeCommand.Down);
        Check("key: nor down to silent", Percent(stuck.Asked), 22);

        bool failed = false;
        try { Do(new PretendVolume { Result = unchecked((int)0x88890004) }, VolumeCommand.Up); }     // device gone
        catch (Exception) { failed = true; }
        Check("key: a failing device is reported", failed, true);
    }

    static void VolumeFeedbackTests()
    {
        Check("volume push: up from elsewhere", VolumeFeature.Announce(false, 0.3, 0.5, false, false), (int?)1);
        Check("volume push: down", VolumeFeature.Announce(false, 0.5, 0.3, false, false), (int?)-1);
        Check("volume push: mute alone is neither", VolumeFeature.Announce(false, 0.5, 0.5, false, true), (int?)0);
        Check("volume push: nothing changed, nothing shown", VolumeFeature.Announce(false, 0.5, 0.5, false, false), (int?)null);
        Check("volume push: our own change is not shown twice", VolumeFeature.Announce(true, 0.3, 0.5, false, false), (int?)null);

        var folder = Directory.CreateTempSubdirectory("shourznotch-volume-").FullName;
        var island = new FakeIsland();
        var context = new FeatureContext
        {
            Activities = new ActivityManager(Dispatcher.CurrentDispatcher), Island = island, Foreground = new Front(),
            Settings = new SettingsStore(folder, inMemory: false), Services = new ServiceHub(), Dispatcher = Dispatcher.CurrentDispatcher, Log = _ => { },
        };
        var feature = new VolumeFeature();
        feature.Show(context, 1, false, 1);
        Check("volume: at 100% the capsule is pushed up", (island.Beside?.Level, island.Beside?.Push), ((double?)1, (int?)1));
        feature.Show(context, 0, false, -1);
        Check("volume: at 0% down", (island.Beside?.Level, island.Beside?.Push), ((double?)0, (int?)-1));

        var settings = context.Settings.Get<VolumeSettings>(VolumeSettings.Section);
        Check("volume: taking the keys is on to begin with", settings.TakeKeys, true);
        Check("volume: the settings have the switch", Texts(feature.CreateSettingsView(context)).Contains("Hide Windows' own volume pop-up"), true);
        settings.TakeKeys = false;
        context.Settings.Save(VolumeSettings.Section);
        ((SettingsStore)context.Settings).Flush();
        Check("volume: the switch is remembered", new SettingsStore(folder, inMemory: false).Get<VolumeSettings>(VolumeSettings.Section).TakeKeys, false);
        Directory.Delete(folder, true);
    }
}
