using System.IO;

namespace ShourZnotch.Core;

static partial class LogicMain
{
    static void HideTests()
    {
        const WindowMode normal = WindowMode.Normal, max = WindowMode.Maximised, full = WindowMode.FullScreen;
        foreach (var (under, listed, any, want) in new[]
        {
            (normal, false, false, normal), (max, false, false, max), (full, false, false, max),
            (normal, false, true, normal), (max, false, true, max), (full, false, true, full),
            (normal, true, false, full), (max, true, false, full), (full, true, false, full),
            (normal, true, true, full), (max, true, true, full), (full, true, true, full),
        })
            Check($"{under}, listed {listed}, any full screen {any}", HideRules.Decide(under, listed, any), want);

        string Parsed(string text) => string.Join("|", HideRules.Parse(text));
        Check("names: .exe removed", Parsed("Game.exe, POWERPNT.EXE"), "Game|POWERPNT");
        Check("names: blanks, semicolons and lines", Parsed(" a ,, ; b\r\n c , .exe "), "a|b|c");
        Check("names: doubles", Parsed("Game, game.exe, Game"), "Game");
        Check("names: empty", Parsed("  "), "");

        var list = new GeneralSettings().HideFor;
        Check("nothing is listed at first", string.Join("|", list), "");
        Check("listed in any letter case", HideRules.Listed("game", new[] { "Game" }), true);
        Check("another program is not listed", HideRules.Listed("chrome", list), false);
        Check("an unknown name is not listed", HideRules.Listed("", list), false);
        Check("an empty list hides for nothing", HideRules.Listed("Game", Array.Empty<string>()), false);

        var folder = Path.Combine(Path.GetTempPath(), "shourznotch-hide-test");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        var store = new SettingsStore(folder, inMemory: false);
        store.Get<GeneralSettings>(GeneralSettings.Section).HideFor = new();
        store.Save(GeneralSettings.Section);
        store.Flush();
        var again = new SettingsStore(folder, inMemory: false).Get<GeneralSettings>(GeneralSettings.Section);
        Check("an emptied list stays empty", again.HideFor.Count, 0);
    }
}
