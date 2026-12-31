using System.IO;
using System.Windows.Threading;
using ShourZnotch.Features.Downloads;
using ShourZnotch.Features.Studio;

namespace ShourZnotch.Core;

static partial class LogicMain
{
    static void SmartTests()
    {
        // Claude's usage limit
        var noon = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
        Check("9:40pm is tonight", ClaudeSessions.Lifts("9:40pm", noon)?.ToLocalTime(), (DateTime?)new DateTime(2026, 12, 23, 21, 40, 0));
        Check("9am seen at noon is tomorrow", ClaudeSessions.Lifts("9am", noon)?.ToLocalTime(), (DateTime?)new DateTime(2026, 12, 24, 9, 0, 0));
        var sessions = new ClaudeSessions();
        HookMessage Line(string name, string? limit = null) => new(name, "s1", null, null, null, Limit: limit);
        sessions.Hook(Line("UserPromptSubmit"), noon);
        var (news, s) = sessions.Hook(Line("StopFailure", "9:40pm"), noon.AddMinutes(1));
        Check("a limit is a failure with its time", (news, s?.Limit), (ClaudeNews.Failed, "9:40pm"));
        sessions.Tick(noon.AddHours(2));
        Check("kept while the limit holds", sessions.All.Count == 1 && sessions.All[0].Limit != null, true);
        sessions.Tick(noon.AddHours(10));
        Check("a tick once it has lifted", sessions.All.Count == 1 && sessions.All[0].Limit == null && !sessions.All[0].Failed, true);
        var parsed = HookMessage.Parse(System.Text.Encoding.UTF8.GetBytes("{\"hook_event_name\":\"StopFailure\",\"session_id\":\"s1\",\"limit\":\"9:40pm\"}"));
        Check("the relay's line carries it", parsed?.Limit, "9:40pm");

        // a USB device that blinks out and back
        var usb = new ShourZnotch.Features.Computer.UsbArrivals();
        var day = new DateTime(2026, 12, 23, 12, 0, 0);
        usb.Gone("mouse", day);
        Check("straight back: the computer reset it", usb.Returned("mouse", day.AddSeconds(2)), true);
        Check("back much later: plugged in", usb.Returned("mouse", day.AddMinutes(3)), false);
        Check("one never seen to leave is new", usb.Returned("stick", day), false);

        // ready again
        var rule = new ReadyRule();
        var t = new DateTime(2026, 12, 23, 12, 0, 0);
        bool At(double seconds, bool hung, bool front = false) => rule.Sample(hung, front, t.AddSeconds(seconds));
        Check("a short freeze is nothing", At(0, true) | At(10, true) | At(12, false) | At(20, false), false);
        At(30, true); At(55, true);
        Check("back for a moment is not yet ready", At(57, false), false);
        Check("back for 3 s after a long freeze is", At(61, false), true);
        Check("said once", At(70, false), false);
        At(80, true); At(105, true);
        Check("not if you are looking at it", At(110, false, front: true) | At(120, false), false);

        // the right files first
        static DownloadItem F(string name) => new(@"C:\d\" + name, 1, DateTime.Now);
        var list = new[] { F("new.exe"), F("a.dwg"), F("b.pdf"), F("c.rvt") };
        string Names(string program) => string.Join(" ", DownloadsFeature.ForProgram(list, program).Select(i => i.Name));
        Check("InDesign: pictures and PDFs up, newest stays", Names("InDesign"), "new.exe b.pdf a.dwg c.rvt");
        Check("Revit: models and drawings up", Names("Revit"), "new.exe a.dwg c.rvt b.pdf");
        Check("elsewhere as Explorer has it", Names("chrome"), "new.exe a.dwg b.pdf c.rvt");
    }
}
