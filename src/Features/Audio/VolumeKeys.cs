using System.Runtime.InteropServices;
using ShourZnotch.Core;

namespace ShourZnotch.Features.Audio;

enum VolumeCommand { Up, Down, Mute }

/// What to do with one key event: keep it from Windows, and what to do to the sound.
readonly record struct KeyAnswer(bool Swallow, VolumeCommand? Command = null);

/// Copies of what the hook has to know as a key arrives. Oldest: when the oldest unfinished command was queued, -1 for none.
readonly record struct GateFlags(bool On, bool Healthy, long Oldest, bool Full, IslandState State);

/// Decides whether ShourZnotch or Windows gets a volume key. No Windows calls and no allocation.
sealed class KeyGate
{
    public const int Mute = 0xAD, Down = 0xAE, Up = 0xAF;
    const long StaleMs = 500, ForgetMs = 1500;

    enum Owner : byte { Nobody, Windows, ShourZnotch }
    readonly Owner[] _owner = new Owner[3];
    readonly long[] _seen = new long[3];

    /// Over a full-screen program there is no hook at all: anti-cheat programs look for one.
    public static bool HookWanted(bool on, IslandState state) => on && state != IslandState.Hidden;

    public KeyAnswer Decide(int key, bool down, long now, in GateFlags flags)
    {
        int i = key - Mute;
        if ((uint)i > 2) return default;
        if (!down)
        {
            bool ours = _owner[i] == Owner.ShourZnotch;      // a release is kept only if its press was
            _owner[i] = Owner.Nobody;
            return new(ours);
        }
        // a release can go missing (the lock screen takes it); a held key never repeats this slowly
        if (now - _seen[i] > ForgetMs) _owner[i] = Owner.Nobody;
        _seen[i] = now;
        if (_owner[i] == Owner.Windows) return default;     // it has the press, so it gets the rest

        // the panel and an open card may leave the capsule no room, so Windows shows the volume there
        bool take = flags.On && flags.Healthy && !flags.Full && (flags.Oldest < 0 || now - flags.Oldest <= StaleMs)
            && flags.State is IslandState.Idle or IslandState.Compact or IslandState.Line or IslandState.AlertWide or IslandState.AlertExpanded;
        bool repeat = _owner[i] == Owner.ShourZnotch;
        _owner[i] = take ? Owner.ShourZnotch : Owner.Windows;
        if (!take) return default;
        return new(true, key switch { Up => VolumeCommand.Up, Down => VolumeCommand.Down, _ => repeat ? null : VolumeCommand.Mute });
    }

    /// The key was already held, and seen by Windows, when the hook went in.
    public void AlreadyDown(int key, long now) { _owner[key - Mute] = Owner.Windows; _seen[key - Mute] = now; }

    /// The hook is out: what was held is no longer known.
    public void Reset() => Array.Clear(_owner);
}

/// Commands waiting for the sound thread. One thread adds, one takes, and nothing is allocated.
sealed class CommandRing
{
    public const int Size = 64;
    readonly (VolumeCommand Command, long At)[] _items = new (VolumeCommand, long)[Size];
    volatile uint _first, _next;

    public bool Full => _next - _first >= Size;
    public long Oldest { get { uint first = _first; return first == _next ? -1 : _items[first % Size].At; } }

    public void Add(VolumeCommand command, long at) { _items[_next % Size] = (command, at); _next++; }

    public bool Peek(out VolumeCommand command)
    {
        uint first = _first;
        command = default;
        if (first == _next) return false;       // look before reading: the other thread may be filling that place
        command = _items[first % Size].Command;
        return true;
    }

    /// Only now is it off the list: a sound call that hangs leaves it there, growing old.
    public void Done() => _first++;
}

/// What a command does to a device, apart from finding the device, so that it can be tried on a pretend one.
static class VolumeStep
{
    const int Tries = 4;        // one press never asks for more than 8%

    /// 2% to the next even step: from 31% up gives 32%, down gives 30%.
    public static float Next(float level, bool up)
    {
        int percent = (int)Math.Round(level * 100);
        int next = up ? (percent / 2 + 1) * 2 : ((percent + 1) / 2 - 1) * 2;
        return Math.Clamp(next, 0, 100) / 100f;
    }

    /// changing is called before each change, so that Windows' report of it can be known as ours.
    public static (float Level, bool Muted, int Push) Apply(IAudioEndpointVolume volume, VolumeCommand command, ref Guid own, Action changing)
    {
        Must(volume.GetMute(out bool muted));
        Must(volume.GetMasterVolumeLevelScalar(out float level));
        if (command == VolumeCommand.Mute)
        {
            changing();
            Must(volume.SetMute(!muted, ref own));
            return (level, !muted, 0);
        }

        int push = command == VolumeCommand.Up ? 1 : -1;
        float target = level, now = level;
        // a device with coarse steps can round 2% back to where it was: ask for more until it moves, but only so far,
        // as one that never reports a change must not be walked all the way to full
        for (int tries = 0; tries < Tries && (tries == 0 || (now - level) * push < 0.004f); tries++)
        {
            target = Next(target, push > 0);
            changing();
            Must(volume.SetMasterVolumeLevelScalar(target, ref own));
            Must(volume.GetMasterVolumeLevelScalar(out now));
        }

        if (push > 0 && muted)
        {
            changing();
            Must(volume.SetMute(false, ref own));
            muted = false;
        }
        return (now, muted, push);
    }

    /// Only a negative result is a failure; "nothing to change" is a positive one.
    public static void Must(int result) => Marshal.ThrowExceptionForHR(result);
}

/// Takes the volume keys before Windows sees them, so that its pop-up does not appear, and sets the volume itself.
/// Two threads of its own, neither the drawing one: the first holds the keyboard hook and only sorts keys, the second
/// makes the sound calls. Whenever in doubt the key goes to Windows, as if ShourZnotch were not there.
sealed class VolumeKeys : IDisposable
{
    /// Whoever holds this has the keys, so that two programs never fight over them.
    const string MutexName = @"Local\ShourZnotch.VolumeKeys";
    const int ReinstallMs = 60_000, RetryMs = 5_000, CheckMs = 5_000, QuietMs = 300;

    readonly Action<float, bool, int> _changed;
    readonly Action<string> _log;
    readonly HookProc _proc;                // kept here: Windows holds only a pointer to it
    readonly KeyGate _gate = new();         // hook thread only
    readonly CommandRing _queue = new();
    readonly AutoResetEvent _wake = new(false), _queued = new(false);
    Thread? _hookThread, _soundThread;
    volatile bool _on, _healthy, _stopping;
    volatile IslandState _state;
    long _quietUntil;
    IMMDeviceEnumerator? _devices;          // sound thread only, as are the two below
    Guid _own = Guid.NewGuid();
    bool _complained;

    /// changed: (level 0..1, muted, push) after a key, called on the sound thread. Nothing happens until Start.
    public VolumeKeys(Action<float, bool, int> changed, Action<string> log)
    {
        _changed = changed;
        _log = log;
        _proc = OnKey;
    }

    public bool On { set { _on = value; _wake.Set(); } }
    public IslandState State { set { _state = value; _wake.Set(); } }
    /// True just after a key changed the sound: what Windows reports then is our own doing.
    public bool Quiet => Environment.TickCount64 < Interlocked.Read(ref _quietUntil);

    public void Start()
    {
        _soundThread = new Thread(SoundLoop) { IsBackground = true, Name = "volume keys: sound" };
        _hookThread = new Thread(HookLoop) { IsBackground = true, Name = "volume keys: hook", Priority = ThreadPriority.Highest };
        _soundThread.Start();
        _hookThread.Start();
    }

    // ---------- hook thread ----------

    /// Windows waits for this before the key goes anywhere, and it sees every key: compare, read, queue, nothing else.
    nint OnKey(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            int key = Marshal.ReadInt32(lParam);        // the key code comes first
            if (key >= KeyGate.Mute && key <= KeyGate.Up)
            {
                int message = (int)wParam;
                bool down = message is WM_KEYDOWN or WM_SYSKEYDOWN;
                if (down || message is WM_KEYUP or WM_SYSKEYUP)
                {
                    long now = Environment.TickCount64;
                    var answer = _gate.Decide(key, down, now, new GateFlags(_on, _healthy, _queue.Oldest, _queue.Full, _state));
                    if (answer.Command is { } command)
                    {
                        _queue.Add(command, now);
                        _queued.Set();
                    }
                    if (answer.Swallow) return 1;
                }
            }
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    void HookLoop()
    {
        Mutex? mutex = null;
        bool mine = false, refused = false;
        nint hook = 0;
        long installed = 0;
        try
        {
            mutex = new Mutex(false, MutexName);
            nint module = GetModuleHandleW(null);
            var wake = new[] { _wake.SafeWaitHandle.DangerousGetHandle() };
            while (!_stopping)
            {
                bool wanted = KeyGate.HookWanted(_on, _state);
                // out when not wanted, and renewed every minute: Windows silently drops a hook that was once too slow
                if (hook != 0 && (!wanted || Environment.TickCount64 - installed >= ReinstallMs))
                {
                    UnhookWindowsHookEx(hook);
                    hook = 0;
                    if (!wanted) _gate.Reset();
                }
                if (!_on && mine) { mutex.ReleaseMutex(); mine = false; }
                if (wanted && !mine) mine = Take(mutex);
                if (wanted && mine && hook == 0)
                {
                    long now = Environment.TickCount64;
                    for (int key = KeyGate.Mute; key <= KeyGate.Up; key++)
                        if (GetAsyncKeyState(key) < 0) _gate.AlreadyDown(key, now);
                    hook = SetWindowsHookExW(WH_KEYBOARD_LL, _proc, module, 0);
                    installed = now;
                    if (hook == 0 && !refused) _log($"volume keys: Windows refused the hook (error {Marshal.GetLastWin32Error()})");
                    refused = hook == 0;
                }
                long wait = !wanted ? -1 : hook == 0 ? RetryMs : Math.Max(0, installed + ReinstallMs - Environment.TickCount64);
                // sleeps until a key or a change; Windows calls OnKey from inside these two
                MsgWaitForMultipleObjectsEx(1, wake, unchecked((uint)wait), QS_ALLINPUT, MWMO_INPUTAVAILABLE);
                while (PeekMessageW(out _, 0, 0, 0, PM_REMOVE)) { }
            }
        }
        catch (Exception ex) { _log($"volume keys: stopped, Windows has the keys: {ex.Message}"); }
        finally
        {
            if (hook != 0) UnhookWindowsHookEx(hook);
            if (mine) mutex!.ReleaseMutex();
            mutex?.Dispose();
        }
    }

    static bool Take(Mutex mutex)
    {
        try { return mutex.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }    // its holder was killed: it is ours now
    }

    // ---------- sound thread ----------

    void SoundLoop()
    {
        try
        {
            _healthy = Sound(null);
            while (!_stopping)
            {
                // while sound is failing no key is queued, so this wakes to look again
                if (!_queued.WaitOne(_healthy ? Timeout.Infinite : CheckMs)) { _healthy = Sound(null); continue; }
                while (!_stopping && _queue.Peek(out var command))
                {
                    _healthy = Sound(command);
                    _queue.Done();
                }
            }
        }
        catch (Exception ex) { _log($"volume keys: sound stopped: {ex.Message}"); }
        finally
        {
            _healthy = false;
            if (_devices != null) Marshal.ReleaseComObject(_devices);
            _devices = null;
        }
    }

    /// Does the command on the default output as it is now; null only reads, to see whether sound works.
    bool Sound(VolumeCommand? command)
    {
        IMMDevice? device = null;
        IAudioEndpointVolume? volume = null;
        try
        {
            _devices ??= (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();
            VolumeStep.Must(_devices.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out device));
            var iid = typeof(IAudioEndpointVolume).GUID;
            VolumeStep.Must(device.Activate(ref iid, ClsCtxAll, 0, out var found));
            volume = (IAudioEndpointVolume)found;
            if (command is { } c)
            {
                var (level, muted, push) = VolumeStep.Apply(volume, c, ref _own,
                    () => Interlocked.Exchange(ref _quietUntil, Environment.TickCount64 + QuietMs));
                _changed(level, muted, push);
            }
            else
            {
                VolumeStep.Must(volume.GetMute(out _));
                VolumeStep.Must(volume.GetMasterVolumeLevelScalar(out _));
            }
            _complained = false;
            return true;
        }
        catch (Exception ex)
        {
            if (!_complained) _log($"volume keys: sound not reachable, Windows has the keys: {ex.Message}");
            _complained = true;
            return false;
        }
        finally
        {
            if (volume != null) Marshal.ReleaseComObject(volume);
            if (device != null) Marshal.ReleaseComObject(device);
        }
    }

    /// Unhooks and ends both threads, waiting at most a second for the two together.
    public void Dispose()
    {
        if (_stopping) return;
        _stopping = true;
        _wake.Set();
        _queued.Set();
        long until = Environment.TickCount64 + 1000;
        bool Ended(Thread? thread) => thread == null || thread.Join((int)Math.Max(0, until - Environment.TickCount64));
        if (Ended(_hookThread) & Ended(_soundThread)) { _wake.Dispose(); _queued.Dispose(); }
    }

    // ---------- Windows ----------

    const int ClsCtxAll = 23, WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
    const uint QS_ALLINPUT = 0x04FF, MWMO_INPUTAVAILABLE = 0x0004, PM_REMOVE = 0x0001;

    delegate nint HookProc(int code, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    struct Message { public nint Window; public uint Id; public nint WParam, LParam; public uint Time; public int X, Y; }

    [DllImport("user32.dll", SetLastError = true)] static extern nint SetWindowsHookExW(int id, HookProc proc, nint module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern uint MsgWaitForMultipleObjectsEx(uint count, nint[] handles, uint milliseconds, uint wakeMask, uint flags);
    [DllImport("user32.dll")] static extern bool PeekMessageW(out Message message, nint window, uint min, uint max, uint remove);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandleW(string? name);
}
