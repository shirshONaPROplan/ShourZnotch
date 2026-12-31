using System.Windows;
using ShourZnotch.Features.Tools;

namespace ShourZnotch.Core;

static partial class LogicMain
{
    static void FadeTests()
    {
        var body = new Rect(205, 8, 230, 37);
        bool At(double x, double y, IslandState state = IslandState.Compact, bool faded = false) =>
            ChromeFade.Fades(state, new Point(x, y), body, faded);
        Check("fades when the pointer is on it", At(320, 20), true);
        Check("and a little before", At(320, 80), true);
        Check("solid when far below", At(320, 200), false);
        Check("solid when far to the side", At(50, 20), false);
        Check("stays faded just past the edge", (At(320, 90), At(320, 90, faded: true)), (false, true));
        Check("the panel stays solid", At(320, 20, IslandState.Panel), false);
        Check("so does an opened activity", At(320, 20, IslandState.Expanded), false);
        Check("and an alert with buttons", At(320, 20, IslandState.AlertExpanded), false);

        Check("solid near a mark that takes a click", ChromeFade.Usable(null, true), true);
        Check("the Claude bubble stays usable over Chrome", ChromeFade.Usable(new ShourZnotch.Features.Studio.ClaudeActivity(() => false), false), true);
        Check("but not otherwise", ChromeFade.Usable(null, false), false);
        Check("Ctrl held on the way in: solid", ChromeFade.Held(true, false, true, false), true);
        Check("and stays so after Ctrl is let go", ChromeFade.Held(true, true, false, true), true);
        Check("pressed only once there it is Chrome's", ChromeFade.Held(true, true, true, false), false);
        Check("gone when the pointer leaves", ChromeFade.Held(false, true, true, true), false);

    }
}
