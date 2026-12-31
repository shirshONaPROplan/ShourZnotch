using System.Runtime.InteropServices;

namespace ShourZnotch.Features.Audio;

/// Splits a piece of sound into five bands, bass to treble. Arithmetic only, no Windows calls.
static class BandMath
{
    /// Samples looked at in one go. A power of two.
    public const int Size = 2048;
    /// Band i runs from Edges[i] up to Edges[i + 1], in hertz.
    static readonly double[] Edges = { 40, 120, 400, 1500, 5000, 14000 };

    static readonly float[] Window = Table(Size, i => 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / Size));      // Hann
    static readonly float[] Cos = Table(Size / 2, i => Math.Cos(-2 * Math.PI * i / Size));
    static readonly float[] Sin = Table(Size / 2, i => Math.Sin(-2 * Math.PI * i / Size));

    static float[] Table(int length, Func<int, double> value)
    {
        var table = new float[length];
        for (int i = 0; i < length; i++) table[i] = (float)value(i);
        return table;
    }

    /// ring: the last Size samples, the oldest at index 'oldest'. re and im: work space of Size each.
    /// five: how strong the sound is in each band; a single full-volume tone gives about 1 in its band.
    public static void Analyse(float[] ring, int oldest, int sampleRate, float[] re, float[] im, Span<float> five)
    {
        for (int i = 0; i < Size; i++)
        {
            re[i] = ring[(oldest + i) & (Size - 1)] * Window[i];
            im[i] = 0;
        }
        Transform(re, im);
        for (int band = 0; band < 5; band++)
        {
            // the bins whose middle frequency lies in the band; a low sample rate leaves the top bands empty
            int from = Bin(Edges[band], sampleRate), to = Bin(Edges[band + 1], sampleRate);
            double power = 0;
            for (int k = from; k < to; k++) power += (double)re[k] * re[k] + (double)im[k] * im[k];
            five[band] = (float)(Math.Sqrt(power / 1.5) * 4 / Size);
        }
    }

    static int Bin(double hertz, int sampleRate) => (int)Math.Clamp(Math.Ceiling(hertz * Size / sampleRate), 1, Size / 2 + 1);

    /// Fast Fourier transform of Size points, in place.
    static void Transform(float[] re, float[] im)
    {
        for (int i = 1, j = 0; i < Size; i++)
        {
            int bit = Size >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        for (int length = 2; length <= Size; length <<= 1)
        {
            int half = length >> 1, step = Size / length;
            for (int start = 0; start < Size; start += length)
                for (int k = 0; k < half; k++)
                {
                    int a = start + k, b = a + half;
                    float c = Cos[k * step], s = Sin[k * step];
                    float x = re[b] * c - im[b] * s, y = re[b] * s + im[b] * c;
                    re[b] = re[a] - x; im[b] = im[a] - y;
                    re[a] += x; im[a] += y;
                }
        }
    }
}

/// Where the music bars get the sound from.
interface ISoundBands
{
    void Start();
    void Stop();
    /// Fills the five bands, bass first. False: there is nothing to listen with.
    bool Read(Span<float> five);
}

/// Listens to what the default output is playing (WASAPI loopback) and splits it into five bands. One
/// background thread creates, uses and releases all of its Windows objects, and only listens between Start and
/// Stop. The other methods only leave it a note, so they never wait and are safe to call from the UI thread.
sealed class SoundBands : ISoundBands, IDisposable
{
    const int ClsCtxAll = 23, Shared = 0, Loopback = 0x00020000, SilentPacket = 0x2;
    const long BufferTime = 2_000_000;                  // 0.2 s, in units of 100 ns
    const int PollMs = 20, QuietMs = 100, RetryMs = 1000;

    static int _liveThreads;
    /// Listening threads running in this program (used by tests).
    internal static int LiveThreads => Volatile.Read(ref _liveThreads);

    readonly Action<string>? _log;
    readonly object _gate = new();
    readonly AutoResetEvent _wake = new(false);
    readonly float[] _published = new float[5];
    Thread? _thread;
    volatile bool _wanted, _quit, _restart, _failed, _listening;

    // used by the listening thread only
    readonly float[] _ring = new float[BandMath.Size], _re = new float[BandMath.Size], _im = new float[BandMath.Size], _five = new float[5];
    int _next, _channels, _rate;
    string _problem = "";
    IMMDeviceEnumerator? _enumerator;
    IMMDevice? _device;
    IAudioClient? _client;
    IAudioCaptureClient? _capture;

    public SoundBands(Action<string>? log = null) => _log = log;

    /// True while sound is really being captured (used by tests).
    internal bool Listening => _listening;

    public void Start()
    {
        lock (_gate)
        {
            if (_quit || _wanted) return;
            _wanted = true;
            if (_thread == null)
            {
                _thread = new Thread(Run) { IsBackground = true, Name = "ShourZnotch sound bands" };
                _thread.SetApartmentState(ApartmentState.MTA);
                _thread.Start();
            }
            _wake.Set();
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (_quit || !_wanted) return;
            _wanted = false;
            Array.Clear(_published);
            _wake.Set();
        }
    }

    /// The default output changed: open the new one. Also gives an output that could not be read another chance.
    public void Restart()
    {
        lock (_gate)
        {
            if (_quit) return;
            _restart = true;
            _failed = false;
            Array.Clear(_published);
            _wake.Set();
        }
    }

    /// Zeros while the output is being opened and in silence. False only once opening it has failed.
    public bool Read(Span<float> five)
    {
        lock (_gate)
        {
            _published.AsSpan().CopyTo(five);
            return !_failed && !_quit;
        }
    }

    public void Dispose()
    {
        Thread? thread;
        lock (_gate)
        {
            if (_quit) return;
            _quit = true;
            _wanted = false;
            Array.Clear(_published);
            _wake.Set();
            thread = _thread;
        }
        thread?.Join(1000);
    }

    // ---------- the listening thread ----------

    void Run()
    {
        Interlocked.Increment(ref _liveThreads);
        bool unsupported = false;
        long retryAt = 0, heardAt = 0;
        while (!_quit)
        {
            // nothing may escape: an exception on this thread would end the whole program
            try
            {
                if (_restart)
                {
                    lock (_gate) { _restart = false; _failed = false; }
                    Close();
                    unsupported = false;
                    retryAt = 0;
                }
                if (!_wanted)
                {
                    if (_listening) { Close(); retryAt = 0; }     // it was working: open again at once next time
                    _wake.WaitOne();
                    continue;
                }
                if (!_listening)
                {
                    // a format that cannot be read waits for Restart; anything else is tried once a second
                    long wait = retryAt - Environment.TickCount64;
                    if (unsupported) _wake.WaitOne();
                    else if (wait > 0) _wake.WaitOne((int)wait);
                    else
                    {
                        retryAt = Environment.TickCount64 + RetryMs;
                        heardAt = 0;
                        Publish(silence: true);
                        if (Open(out unsupported)) { _failed = false; _problem = ""; }
                        else { _failed = true; Close(); }
                    }
                    continue;
                }

                _wake.WaitOne(PollMs);
                if (!_wanted || _restart || _quit) continue;
                if (!Drain(out bool got))
                {
                    Report("the output went away");
                    Publish(silence: true);
                    Close();
                    continue;
                }
                long now = Environment.TickCount64;
                if (got)
                {
                    heardAt = now;
                    BandMath.Analyse(_ring, _next, _rate, _re, _im, _five);
                    Publish(silence: false);
                }
                else if (now - heardAt >= QuietMs) Publish(silence: true);       // Windows sends nothing in silence
            }
            catch (Exception ex)
            {
                Report(ex.Message);
                _failed = true;
                Publish(silence: true);
                Close();
                if (!_quit) _wake.WaitOne(RetryMs);
            }
        }
        Close();
        Interlocked.Decrement(ref _liveThreads);
    }

    /// Hands the bands to Read. silence also forgets the old sound, so that it cannot come back later.
    void Publish(bool silence)
    {
        if (silence) { Array.Clear(_ring); Array.Clear(_five); }
        lock (_gate)
        {
            if (_wanted && !_restart) _five.CopyTo(_published, 0);
        }
    }

    bool Open(out bool unsupported)
    {
        unsupported = false;
        _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();
        if (_enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out var device) != 0) return Report("no sound output");
        _device = device;
        var iid = typeof(IAudioClient).GUID;
        if (_device.Activate(ref iid, ClsCtxAll, 0, out var client) != 0) return Report("the output cannot be opened");
        _client = (IAudioClient)client;
        if (_client.GetMixFormat(out nint format) != 0) return Report("the output has no format");
        try
        {
            if (!MixFormat.IsFloat32(format, out _channels, out _rate))
            {
                unsupported = true;
                return Report("the output's sound format is not one ShourZnotch reads");
            }
            int hr = _client.Initialize(Shared, Loopback, BufferTime, 0, format, 0);
            if (hr < 0) return Report($"listening was refused (0x{hr:X8})");
        }
        finally { Marshal.FreeCoTaskMem(format); }
        iid = typeof(IAudioCaptureClient).GUID;
        if (_client.GetService(ref iid, out var capture) != 0) return Report("listening is not offered");
        _capture = (IAudioCaptureClient)capture;
        if (_client.Start() < 0) return Report("listening did not start");
        _next = 0;
        _listening = true;
        return true;
    }

    /// Logs a problem once, not again on every retry. Returns false, for Open to pass on.
    bool Report(string problem)
    {
        if (problem != _problem) _log?.Invoke($"sound bars: {problem}");
        _problem = problem;
        return false;
    }

    /// Takes every waiting packet into the ring, mixed to one channel. False: the device is gone.
    unsafe bool Drain(out bool got)
    {
        got = false;
        while (_wanted && !_quit)
        {
            if (_capture!.GetNextPacketSize(out uint waiting) < 0) return false;
            if (waiting == 0) break;
            if (_capture.GetBuffer(out nint data, out uint frames, out uint flags, 0, 0) < 0) return false;
            if (frames == 0) break;
            var samples = (float*)data;
            bool silent = (flags & SilentPacket) != 0;      // then the data is to be ignored
            for (uint f = 0; f < frames; f++)
            {
                float sum = 0;
                if (!silent)
                    for (int c = 0; c < _channels; c++) sum += samples[f * _channels + c];
                _ring[_next] = sum / _channels;
                _next = (_next + 1) & (BandMath.Size - 1);
            }
            got = true;
            if (_capture.ReleaseBuffer(frames) < 0) return false;
        }
        return true;
    }

    void Close()
    {
        _listening = false;
        try { _client?.Stop(); }
        catch (Exception ex) { Report(ex.Message); }
        Release(ref _capture);
        Release(ref _client);
        Release(ref _device);
        Release(ref _enumerator);
    }

    static void Release<T>(ref T? com) where T : class
    {
        // once for each time it was handed to us; AudioService may hold the same object
        if (com != null) Marshal.ReleaseComObject(com);
        com = null;
    }
}
