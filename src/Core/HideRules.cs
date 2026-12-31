namespace ShourZnotch.Core;

/// What the island does about the program under it. FullScreen means "stay hidden" everywhere else in ShourZnotch.
static class HideRules
{
    /// under: the raw mode of the window under the island. listed: that window, or the one in front, belongs to a program on the hide list.
    public static WindowMode Decide(WindowMode under, bool listed, bool hideInAnyFullScreen) =>
        listed ? WindowMode.FullScreen
        : under == WindowMode.FullScreen && !hideInAnyFullScreen ? WindowMode.Maximised
        : under;

    /// "Game.exe, POWERPNT" -> Game, POWERPNT
    public static List<string> Parse(string text) =>
        text.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4].Trim() : n)
            .Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public static bool Listed(string process, IReadOnlyCollection<string>? list) =>
        process.Length > 0 && list != null && list.Contains(process, StringComparer.OrdinalIgnoreCase);
}
