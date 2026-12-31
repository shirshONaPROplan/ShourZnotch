using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using ShourZnotch.Core;

namespace ShourZnotch;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        string? Value(string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        var data = Path.GetFullPath(Value("--data") ?? Path.Combine(AppContext.BaseDirectory, "data"));
        var instance = Value("--instance") ?? "main";

        try
        {
            // for measuring: draw with the processor instead of a graphics chip
            if (args.Contains("--software")) System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            if (args.Contains("--signal")) return Signal(args, data);
            if (args.Contains("--snapshot"))
            {
                var folder = Path.GetFullPath(Value("--snapshot") ?? "snapshots");
                _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                Log.Init(Path.Combine(folder, "errors.txt"));
                return Snapshot.Run(folder, Value("--only"), Value("--look") ?? "both");
            }
            if (args.Contains("--bench")) return RunBench(Value("--bench") ?? "bench.txt", Value("--hold"), args.Contains("--panel"));
            if (args.Contains("--perf"))
                return Usage.Log10Minutes(Path.GetFullPath(Value("--perf") is { } f && !f.StartsWith("--") ? f : Path.Combine(data, "perf.csv")),
                    double.TryParse(Value("--minutes"), NumberStyles.Float, CultureInfo.InvariantCulture, out var minutes) ? minutes : 10);
            if (args.Contains("--demo")) return RunDemo(Value("--look"), data);
            return Run(data, instance);
        }
        catch (Exception ex)
        {
            Log.Write($"ShourZnotch stopped with an error: {ex}");
            return 1;
        }
    }

    static Application CreateApplication()
    {
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        application.DispatcherUnhandledException += (_, e) => { Log.Write($"Error: {e.Exception}"); e.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"Fatal: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Write($"Task error: {e.Exception}"); e.SetObserved(); };
        return application;
    }

    static int Run(string data, string instance)
    {
        using var mutex = new Mutex(true, $@"Local\ShourZnotch.{instance}", out bool first);
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\ShourZnotch.{instance}.open");
        if (!first)
        {
            Native.AllowSetForegroundWindow(-1);    // let the running copy take the keyboard
            signal.Set();
            return 0;
        }

        Log.Init(Path.Combine(data, "shourznotch.log"));
        var application = CreateApplication();
        var shourznotch = new ShourZnotchApp(application, data, instance);
        RegisteredWaitHandle? wait = null;
        application.Startup += (_, _) =>
        {
            try
            {
                shourznotch.Start();
                wait = ThreadPool.RegisterWaitForSingleObject(signal,
                    (_, _) => application.Dispatcher.InvokeAsync(shourznotch.OpenPanel), null, Timeout.Infinite, false);
            }
            catch (Exception ex)
            {
                Log.Write($"Could not start: {ex}");
                application.Shutdown(1);
            }
        };
        application.SessionEnding += (_, _) => shourznotch.Stop();
        application.Exit += (_, _) => shourznotch.Stop();
        int code = application.Run();
        wait?.Unregister(null);
        GC.KeepAlive(mutex);
        return code;
    }

    static int RunBench(string file, string? hold, bool panel)
    {
        Log.Init(Path.GetFullPath(file) + ".log");
        var application = CreateApplication();
        application.Startup += (_, _) => { if (hold == null) Bench.Start(application, file, panel); else Bench.Hold(application, file, hold); };
        return application.Run();
    }

    static int RunDemo(string? look, string data)
    {
        Log.Init(Path.Combine(data, "shourznotch.log"));
        var application = CreateApplication();
        application.Startup += (_, _) =>
        {
            var window = new IslandWindow();
            window.Show();
            DemoRunner.Start(window, look == "notch" ? IslandLook.Notch : IslandLook.Pill);
            window.Surface.MouseRightButtonUp += (_, _) => { window.Quit(); application.Shutdown(); };
        };
        return application.Run();
    }

    /// --signal id title [--progress 0..1] [--text "..."] [--done]: writes data\signals\id.json (DESIGN B3).
    static int Signal(string[] args, string data)
    {
        int at = Array.IndexOf(args, "--signal");
        if (at + 2 >= args.Length || args[at + 1].StartsWith("--") || args[at + 2].StartsWith("--")) return 2;
        string id = args[at + 1], title = args[at + 2];
        string? Value(string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        var safe = new StringBuilder();
        foreach (var c in id) safe.Append(char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_');
        if (safe.Length > 64) safe.Length = 64;

        double? progress = double.TryParse(Value("--progress"), NumberStyles.Float, CultureInfo.InvariantCulture, out var p)
            ? Math.Clamp(p, 0, 1) : null;
        static string Cut(string s) => s.Length > 80 ? s[..80] : s;
        var json = JsonSerializer.Serialize(new
        {
            id,
            title = Cut(title),
            text = Cut(Value("--text") ?? ""),
            progress,
            state = args.Contains("--error") ? "error" : args.Contains("--done") ? "done" : "running",
            glyph = (string?)null,
        });

        var folder = Path.Combine(data, "signals");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, safe + ".json");
        File.WriteAllText(file + ".tmp", json);
        File.Move(file + ".tmp", file, true);
        return 0;
    }
}
