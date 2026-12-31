namespace ShourZnotch.Core;

/// Settings section "general". Start with Windows is not stored here; it is read from the registry (Autostart).
public sealed class GeneralSettings
{
    public const string Section = "general";

    /// Over a maximised window: thin line when nothing is active, the normal pill when something is.
    public const string OverAuto = "auto";
    /// Over a maximised window: always the thin line (peeks and hovering reveal the pill).
    public const string OverLine = "line";
    /// Over a maximised window: behave as on the desktop.
    public const string OverStay = "stay";

    public IslandLook Look { get; set; } = IslandLook.Pill;
    public double Scale { get; set; } = 1.0;
    /// See-through, with a shine and a brighter edge, instead of solid black.
    public bool Glass { get; set; }
    public bool ClickOpensApp { get; set; } = true;
    public bool HoverExpands { get; set; } = true;
    /// The island moves to the screen the pointer is on; false = it stays on the main screen.
    public bool FollowPointer { get; set; } = true;
    /// Draw with a graphics chip. Off: the processor draws, which saves about 50 MB of memory and all graphics memory.
    public bool UseGraphicsChip { get; set; }
    public string OverMaximised { get; set; } = OverAuto;
    public bool ReduceMotion { get; set; }
    /// The island grows with a quicker spring.
    public bool OpenFaster { get; set; } = true;
    public bool HotkeyEnabled { get; set; } = true;
    public bool AlertsOverMaximised { get; set; } = true;
    /// Programs (names without .exe) that hide the island completely, in a window or full screen. May be empty.
    public List<string> HideFor { get; set; } = new();
    /// True: hide over every full-screen program, as ShourZnotch did at first.
    public bool HideInAnyFullScreen { get; set; }
    public string? LastPage { get; set; }
    /// Features the user switched off / on (defaults differ per feature, hence two lists).
    public List<string> DisabledFeatures { get; set; } = new();
    public List<string> EnabledFeatures { get; set; } = new();
}
