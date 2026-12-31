using System.IO;
using System.Windows.Threading;
using ShourZnotch.Features.Computer;
using ShourZnotch.Features.Studio;

namespace ShourZnotch.Core;

static partial class LogicMain
{
    static void AwayTests()
    {
        var folder = Path.Combine(Path.GetTempPath(), "shourznotch-away-test");
        Directory.CreateDirectory(folder);
        var island = new FakeIsland();
        var manager = new ActivityManager(Dispatcher.CurrentDispatcher);
        var services = new ServiceHub();
        var context = new FeatureContext
        {
            Activities = manager, Island = island, Foreground = new Front(), Settings = new SettingsStore(folder, inMemory: true),
            Services = services, Dispatcher = Dispatcher.CurrentDispatcher, Log = _ => { },
        };

        // ---- safe to unplug ----
        var real = StickDrives.Find();
        Out.AppendLine($"USB sticks in this computer now: {real.Count}");
        Check("only removable drives are ever offered, never Windows' own",
            real.All(s => new DriveInfo(s.Letter + ":").DriveType == DriveType.Removable && s.Letter != char.ToUpperInvariant(Environment.SystemDirectory[0])), true);

        var stick = new Stick('E', "SANDISK", @"USB\VID_0781&PID_5581\1");
        var plugged = new List<Stick> { stick };
        var asked = new List<Stick>();
        bool answer = false;
        var eject = new EjectFeature { Find = () => plugged.ToList(), Eject = s => { asked.Add(s); return answer; } };
        eject.Start(context);
        try
        {
            void Settle(Task task) { for (int i = 0; i < 100 && !task.IsCompleted; i++) Pump(20); Pump(50); }
            Settle(eject.Scan());
            Check("a stick that is in: its mark", island.Marks.ContainsKey("eject"), true);
            Check("which fades over Chrome and ranks last", (island.Marks["eject"].FadesOverChrome, island.Marks["eject"].Rank), (true, 9));
            Check("and its card is nowhere until opened", ActivityManager.Arrange(manager.Active).Centre == null, true);
            island.Marks["eject"].Clicked!();
            Check("a press on the mark only opens the card", (island.Asked?.Id, asked.Count), ("eject", 0));

            Settle(eject.Remove(stick));
            Check("something open: it stays", (island.Beside?.Text, island.Marks.ContainsKey("eject")), ("Still in use", true));
            var card = island.Collapsed;
            answer = true;
            Settle(eject.Remove(stick));
            Check("ejected: said, mark gone, island closed", (island.Beside?.Text, island.Marks.ContainsKey("eject"), island.Collapsed > card), ("Safe to unplug", false, true));

            plugged.Clear(); plugged.Add(stick); Settle(eject.Scan());
            plugged[0] = stick with { Device = @"USB\VID_1111&PID_2222\9" };
            asked.Clear();
            Settle(eject.Remove(stick));
            Check("the letter is another device now: nothing is ejected", asked.Count, 0);
        }
        finally { eject.Stop(); }

        // ---- while you were away ----
        var idle = TimeSpan.Zero;
        var now = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
        var away = new AwayFeature { Idle = () => idle, Now = () => now };
        away.Start(context);
        try
        {
            island.Beside = null;
            away.Add("download", "a"); idle = TimeSpan.Zero; away.Look();
            Check("you were there: nothing to say", island.Beside == null, true);
            idle = TimeSpan.FromMinutes(5);
            away.Add("download", "a"); away.Add("download", "b"); away.Add("download", "b");
            away.Look();
            Check("still away: it waits", island.Beside == null, true);
            idle = TimeSpan.Zero; island.State = IslandState.Hidden; away.Look();
            Check("held behind a full-screen program", island.Beside == null, true);
            island.State = IslandState.Idle; away.Look();
            Check("one kind is named", island.Beside?.Text, "2 downloads");
            island.Beside = null; away.Look();
            Check("said once", island.Beside == null, true);
            away.Locked(true);
            away.Add("render", "r"); away.Add("claude", "s1"); away.Add("download", "c");
            away.Locked(false); away.Look();
            Check("not the instant you unlock", island.Beside == null, true);
            now = now.AddSeconds(4); away.Look();
            Check("several kinds", island.Beside?.Text, "3 while away");
            Check("others reach it through the services", services.Get<IAwayNews>() != null, true);
        }
        finally { away.Stop(); }
    }
}
