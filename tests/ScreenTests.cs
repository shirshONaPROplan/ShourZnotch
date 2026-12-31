namespace ShourZnotch.Core;

static partial class LogicMain
{
    static void ScreenTests()
    {
        // two screens side by side: 1 on the left (primary), 2 on the right
        int x = 100;
        long now = 1000;
        bool busy = false;
        var tracker = new MonitorTracker
        {
            Cursor = () => new Native.POINT { X = x, Y = 500 },
            ScreenAt = p => p.X < 1920 ? 1 : 2,
            Primary = () => 1,
            Now = () => now,
            Busy = () => busy,
        };
        int moves = 0;
        tracker.Moved += () => moves++;
        void After(int ms) { now += ms; tracker.Poll(); }

        tracker.Start(follow: true);
        Check("starts on the pointer's screen", tracker.Current, (nint)1);
        x = 2500; After(250);
        Check("not at once", tracker.Current, (nint)1);
        After(200); Check("not before 0.4 s", tracker.Current, (nint)1);
        After(200); Check("moves after 0.4 s", tracker.Current, (nint)2);
        Check("moved once", moves, 2);
        x = 100; After(250); x = 2500; After(100); x = 100; After(250); After(100);
        Check("a quick look across does not move it", tracker.Current, (nint)2);
        After(450); Check("a longer one does", tracker.Current, (nint)1);

        After(MonitorTracker.SlowAfter > 0 ? (int)MonitorTracker.SlowAfter + 10 : 0);
        Check("once a second after 5 quiet minutes", tracker.Interval, TimeSpan.FromSeconds(1));
        x = 2500; After(1000); After(450);
        Check("still moves when slow", tracker.Current, (nint)2);
        Check("and speeds up again", tracker.Interval, TimeSpan.FromMilliseconds(250));

        busy = true; x = 100; After(250); After(600);
        Check("stays while something is open", tracker.Current, (nint)2);
        busy = false; After(250); After(450);
        Check("follows once closed", tracker.Current, (nint)1);

        tracker.Start(follow: false);
        x = 2500; After(250); After(600);
        Check("main screen only: stays on the primary", tracker.Current, (nint)1);
        tracker.Dispose();
    }
}
