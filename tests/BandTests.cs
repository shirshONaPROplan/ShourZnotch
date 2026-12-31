using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using ShourZnotch.Features.Audio;
using ShourZnotch.Features.NowPlaying;
using ShourZnotch.Features.Privacy;

namespace ShourZnotch.Core;

static partial class LogicMain
{
    sealed class FakeBands : ISoundBands
    {
        public float[] Now = new float[5];
        public bool Available = true, Running;
        public void Start() => Running = true;
        public void Stop() => Running = false;
        public bool Read(Span<float> five) { Now.AsSpan().CopyTo(five); return Available; }
    }

    static partial void BandTests()
    {
        BandMathTests();
        MixFormatTests();
        BarTests();
        CaptureFollowsBarsTest();
        SoundBandsTests();
        MusicBandsWiringTest();
    }

    static float[] BandsOf(double hertz, int rate, double loudness = 0.5)
    {
        var ring = new float[BandMath.Size];
        const int oldest = 700;                 // anywhere in the ring
        for (int i = 0; i < ring.Length; i++)
            ring[(oldest + i) % ring.Length] = (float)(loudness * Math.Sin(2 * Math.PI * hertz * i / rate));
        var five = new float[5];
        BandMath.Analyse(ring, oldest, rate, new float[BandMath.Size], new float[BandMath.Size], five);
        return five;
    }

    static void BandMathTests()
    {
        double[] tones = { 80, 250, 800, 3000, 8000 };
        foreach (int rate in new[] { 44100, 48000 })
            for (int band = 0; band < 5; band++)
            {
                var five = BandsOf(tones[band], rate);
                Check($"{tones[band]} Hz at {rate}: its own bar is the strongest", Array.IndexOf(five, five.Max()), band);
                Check($"{tones[band]} Hz at {rate}: about as strong as the tone", five[band] > 0.4f && five[band] < 0.55f, true);
                Check($"{tones[band]} Hz at {rate}: the others are far weaker", five.Where((_, i) => i != band).Max() < 0.05f, true);
            }
        Check("silence gives zeros", BandsOf(800, 48000, 0).All(v => v == 0), true);
        var narrow = BandsOf(800, 8000);        // a headset in call mode
        Check("8000 samples a second: the middle still works", Array.IndexOf(narrow, narrow.Max()), 2);
        Check("and the band above its range stays empty", narrow[4], 0f);
    }

    static void MixFormatTests()
    {
        bool Read(ushort tag, ushort bits, ushort extra, string? sub)
        {
            var bytes = new byte[40];
            BitConverter.GetBytes(tag).CopyTo(bytes, 0);
            BitConverter.GetBytes((ushort)2).CopyTo(bytes, 2);
            BitConverter.GetBytes(48000).CopyTo(bytes, 4);
            BitConverter.GetBytes(bits).CopyTo(bytes, 14);
            BitConverter.GetBytes(extra).CopyTo(bytes, 16);
            if (sub != null) new Guid(sub).ToByteArray().CopyTo(bytes, 24);
            var memory = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, memory, bytes.Length);
            bool ok = MixFormat.IsFloat32(memory, out int channels, out int rate);
            Marshal.FreeHGlobal(memory);
            return ok && channels == 2 && rate == 48000;
        }
        const string floating = "00000003-0000-0010-8000-00aa00389b71", whole = "00000001-0000-0010-8000-00aa00389b71";
        Check("format: plain float", Read(3, 32, 0, null), true);
        Check("format: extended float", Read(0xFFFE, 32, 22, floating), true);
        Check("format: extended whole numbers are refused", Read(0xFFFE, 32, 22, whole), false);
        Check("format: 16-bit is refused", Read(1, 16, 0, null), false);
    }

    static void Play(Waveform wave, double seconds)
    {
        for (double t = 0; t < seconds; t += 0.031) wave.Step(0.031);
    }

    static bool AtRest(Waveform wave) => Enumerable.Range(0, 5).All(i => wave.Level(i) < 0.17);

    static void BarTests()
    {
        float peak = 0.5f;
        var bands = new FakeBands();
        var model = new NowPlayingModel { Playing = true };
        var wave = new Waveform(model, () => peak, bands);

        bands.Now = new[] { 0.3f, 0, 0, 0, 0 };
        Play(wave, 1);
        Check("only bass: the first bar stands up", wave.Level(0) > 0.9, true);
        Check("and the others rest", Enumerable.Range(1, 4).All(i => wave.Level(i) < 0.17), true);
        bands.Now = new[] { 0.3f, 0, 0, 0, 0.01f };
        Play(wave, 1);
        Check("weak treble has its own gain", wave.Level(4) > 0.9, true);

        bands.Now = new float[5];
        peak = 0;
        Play(wave, 2);
        Check("no data: the bars fall to rest", AtRest(wave), true);

        var faint = new Waveform(model, () => 0f, new FakeBands { Now = new[] { 0.00003f, 0.00003f, 0.00003f, 0.00003f, 0.00003f } });
        Play(faint, 1);
        Check("next to nothing stays near rest", Enumerable.Range(0, 5).All(i => faint.Level(i) < 0.25), true);
        var quiet = new Waveform(model, () => 0.02f, new FakeBands { Now = new[] { 0.004f, 0.004f, 0.004f, 0.004f, 0.004f } });
        Play(quiet, 1);
        Check("quiet music still moves fully", Enumerable.Range(0, 5).All(i => quiet.Level(i) > 0.9), true);
        // music is much weaker at the top than at the bottom, and weaker still when turned down
        var sloped = new Waveform(model, () => 0.02f, new FakeBands { Now = new[] { 0.01f, 0.006f, 0.002f, 0.001f, 0.0005f } });
        Play(sloped, 1);
        Check("and its weak treble moves clearly", sloped.Level(4) > 0.9, true);

        // no bands to be had: exactly the movement there was before
        var none = new Waveform(model, () => 0.5f, new FakeBands { Available = false });
        var old = new Waveform(model, () => 0.5f);
        Play(none, 0.7); Play(old, 0.7);
        Check("unavailable: same as without bands", Enumerable.Range(0, 5).All(i => none.Level(i) == old.Level(i)), true);
        Check("and it moves", AtRest(none), false);

        // bands empty while the meter hears something (protected sound)
        var silent = new FakeBands();
        var shy = new Waveform(model, () => 0.5f, silent);
        Play(shy, 0.9);
        Check("empty bands: wait a second first", AtRest(shy), true);
        Play(shy, 0.6);
        Check("then move the old way", AtRest(shy), false);
        silent.Now = new[] { 0.3f, 0, 0, 0, 0 };
        Play(shy, 1);
        Check("real bands take over again at once", shy.Level(0) > 0.9 && shy.Level(2) < 0.17, true);

        var idle = new Waveform(model, () => 0.005f, new FakeBands());
        Play(idle, 3);
        Check("real silence never starts the old movement", AtRest(idle), true);

        model.Playing = false;
        model.Notify();
        bands.Now = new[] { 0.3f, 0.3f, 0.3f, 0.3f, 0.3f };
        Play(wave, 1);
        Check("paused: dots, whatever is playing elsewhere", AtRest(wave), true);
    }

    /// The real element in a window off screen: listening goes on exactly while the bar timer runs.
    static void CaptureFollowsBarsTest()
    {
        bool light = Decor.Light;
        Decor.SetLight(false);
        var bands = new FakeBands();
        var model = new NowPlayingModel { Playing = true };
        var wave = new Waveform(model, () => 0.5f, bands);
        void Say(bool playing) { model.Playing = playing; model.Notify(); }
        (bool, bool) Now() => (wave.Ticking, bands.Running);
        Check("not on screen: not listening", bands.Running, false);

        // a bare window handle: the test program's Application has already shut down and shows no more WPF windows
        var holder = new Border { Child = wave };
        var window = new HwndSource(new HwndSourceParameters("shourznotch-bands-test")
        {
            PositionX = -4000, PositionY = 0, Width = 100, Height = 60,
            WindowStyle = unchecked((int)0x90000000),           // popup, visible
            ExtendedWindowStyle = 0x08000080,                   // never takes focus, not on the taskbar
        }) { RootVisual = holder };
        Pump(200);
        Check("on screen and playing: listening", Now(), (true, true));
        Say(false); Pump(1500);
        Check("paused: stops", Now(), (false, false));
        Say(true); Pump(100);
        Check("playing again: listens", Now(), (true, true));
        Decor.SetLight(true);
        Check("light mode: the bars keep moving, only slower", Now(), (true, true));
        Decor.SetLight(false); Decor.SetLocked(true);
        Check("screen locked: stops", Now(), (false, false));
        Decor.SetLocked(false);
        Check("allowed to move: listens", Now(), (true, true));
        wave.Visibility = Visibility.Collapsed; Pump(50);
        Check("hidden: stops", Now(), (false, false));
        Say(false); Say(true); Pump(100);
        Check("music starting while hidden: still not listening", Now(), (false, false));
        wave.Visibility = Visibility.Visible; Pump(100);
        Check("shown again: listens", Now(), (true, true));
        holder.Child = null; Pump(200);
        Check("taken off the island: stops", Now(), (false, false));
        window.Dispose();
        Decor.SetLight(light);
    }

    /// The real thing, on whatever this computer has; it only listens and makes no sound.
    static void SoundBandsTests()
    {
        int before = SoundBands.LiveThreads;
        long from = DateTime.UtcNow.ToFileTimeUtc();
        var problems = new List<string>();
        var sound = new SoundBands(line => { lock (problems) problems.Add(line); });
        Check("no thread until it is needed", SoundBands.LiveThreads, before);
        for (int i = 0; i < 200; i++)
        {
            sound.Start();
            if (i % 20 == 0) Pump(30);
            sound.Stop();
        }
        // a busy computer can be slow to open the output, so wait for an answer either way
        void Settle()
        {
            Pump(200);
            for (int i = 0; i < 60 && !sound.Listening && sound.Read(new float[5]); i++) Pump(50);
        }
        sound.Start();
        Settle();
        Check("200 starts and stops: one thread", SoundBands.LiveThreads - before, 1);
        bool listening = sound.Listening;
        Check("Read says whether there is something to listen with", sound.Read(new float[5]), listening);
        lock (problems) Out.AppendLine($"sound bars on this computer: listening = {listening} {string.Join("; ", problems)}");
        Check("listening to the speakers does not count as using the microphone", ConsentStore.Read("microphone")
            .Any(e => e.Key.Contains("ShourZnotch.Tests") && (e.Stop == 0 || e.Start >= from)), false);
        sound.Restart();
        Settle();
        Check("after a restart it listens as before", sound.Listening, listening);
        sound.Stop();
        Pump(200);
        Check("stopped: not listening", sound.Listening, false);
        sound.Dispose();
        Check("disposed: no thread left", SoundBands.LiveThreads, before);
        sound.Start(); sound.Restart(); sound.Stop(); sound.Dispose();
        Pump(100);
        Check("and nothing brings it back", SoundBands.LiveThreads, before);
        Check("a disposed one has nothing to read", sound.Read(new float[5]), false);
    }

    static void MusicBandsWiringTest()
    {
        var folder = System.IO.Directory.CreateTempSubdirectory("shourznotch-bands-").FullName;
        var context = new FeatureContext
        {
            Activities = new ActivityManager(Dispatcher.CurrentDispatcher), Island = new FakeIsland(), Foreground = new Front(),
            Settings = new SettingsStore(folder, inMemory: true), Services = new ServiceHub(), Dispatcher = Dispatcher.CurrentDispatcher, Log = _ => { },
        };
        int before = SoundBands.LiveThreads;
        var feature = new NowPlayingFeature { SessionFilter = _ => false, PeakOverride = () => 0.5f };
        feature.Start(context);
        Check("with a stand-in meter nothing is captured", feature.Bands == null, true);
        feature.Stop();
        feature.PeakOverride = null;
        feature.Start(context);
        var bands = feature.Bands;
        Check("the music has bands", bands != null, true);
        Check("but no listening while no bars are shown", SoundBands.LiveThreads, before);
        feature.Stop();
        Check("switched off: let go", feature.Bands == null && bands!.Read(new float[5]) == false, true);
        System.IO.Directory.Delete(folder, true);
    }
}
